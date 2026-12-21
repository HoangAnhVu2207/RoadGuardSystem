using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task GuardPointOnlineOriginAsync(Guid project, Guid origin, CancellationToken token)
    {
        // A staged signed identity cannot be taken over through an unsigned online command.
        var bound = await db.Set<OfflineOperationBinding>().FromSqlInterpolated(
            $"SELECT * FROM [OfflineOperationBindings] WITH (UPDLOCK,HOLDLOCK) WHERE [ProjectId]={project} AND [OriginId]={origin}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (bound is not null) Deny(409, "origin_content_conflict");
    }

    private static readonly JsonSerializerOptions PointWireJson = new(JsonSerializerDefaults.Web)
    { UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow };

    public async Task<OfflinePointEffect> ApplyInTransactionAsync(OfflinePointCoreCommand command, CancellationToken token)
    {
        if (command.Operation.SchemaVersion == 4) return await ApplyPolicyInTransactionAsync(command, token);
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Point sync shares the admitted item transaction.");
        var operation = command.Operation;
        var validator = new OfflineAdmissionValidator(db, clock);
        var admission = command.Admission;
        var proof = await validator.ValidatePointAsync(operation, command.ProjectId,
            new(command.CallerId, command.CallerRole, operation.OriginalActorId, admission.GrantId.HasValue ? "HANDOVER" : "SYNC",
                false, admission.GrantId, admission.AdmissionId), token);
        if (proof.AdmissionId != admission.AdmissionId || proof.EffectId != operation.EffectId ||
            proof.CorePayloadHash != operation.CorePayloadHash) throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");
        if (!await db.Projects.AnyAsync(x => x.Id == command.ProjectId && x.Status == ProjectStatus.Active, token))
            throw new OfflineAdmissionRejectedException(409, "project_not_active");
        var payload = operation.Point!;
        var actor = operation.OriginalActorId; var project = command.ProjectId;
        var transport = new PointTransport(proof.AdmissionId, operation.EffectId, proof.CorePayloadHash, command.CallerId, payload.OccurredAt);
        T Body<T>() => payload.Body.Deserialize<T>(PointWireJson) ?? throw new ArgumentException("A typed point command is required.");
        try
        {
            Mutation outcome;
            if (payload.Action == "record")
            {
                var input = Body<FieldRepairPointCreateInput>();
                var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == proof.SnapshotId && x.ProjectId == project, token);
                using var recorded = JsonDocument.Parse(snapshot.SnapshotJson);
                var pin = recorded.RootElement.GetProperty(OfflineFieldPointProtocol.SnapshotProperty).GetProperty("points")
                    .EnumerateArray().SingleOrDefault(x => x.GetProperty("id").GetGuid() == payload.PointId);
                if (pin.ValueKind == JsonValueKind.Object) transport = transport with { RecordPointVersion = pin.GetProperty("version").GetString() };
                outcome = await RecordPointCoreAsync(actor, project, operation.TaskId, input, command.ExpectedVersion, token, transport);
            }
            else
            {
                var source = await FindAsync(project, payload.PointId, true, token);
                var point = await Points.FromSqlInterpolated($"SELECT * FROM [FieldRepairPoints] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={payload.PointId}")
                    .SingleOrDefaultAsync(x => x.ProjectId == project, token);
                if (point is null || source is null) Deny(409, "dependency_not_committed");
                if (point.ParentTaskId != operation.TaskId || point.ParentAssignmentId != operation.AssignmentId || point.CrewId != actor)
                    Deny(403, "access_forbidden");
                RequireVersion(command.ExpectedVersion, point.RowVersion);
                var photos = new List<FieldPointPhotoInput>();
                foreach (var capture in payload.Captures)
                {
                    var declaration = OfflinePointCaptures.Declarations(operation).Single(x => x.CaptureOriginId == capture.CaptureOriginId);
                    var admitted = await validator.ResolveDeclaredEvidenceAsync(project, point.ParentTaskId, proof.AdmissionId, actor, declaration, token);
                    if (admitted is null) Deny(409, "evidence_verification_pending");
                    var purpose = capture.Purpose switch { "BEFORE" => FieldPointEvidencePurpose.Before, "MEASUREMENT" => FieldPointEvidencePurpose.Measurement, _ => FieldPointEvidencePurpose.After };
                    var file = await VerifiedNativePointPhotoAsync(point, admitted.FileId, purpose, token);
                    if (file is null) Deny(409, "evidence_scope_mismatch");
                    photos.Add(new(file.FileId, capture.CaptureOriginId, capture.Purpose, file.Checksum, file.Version,
                        capture.CapturedAt, capture.Facts));
                }
                if (payload.Action == "source")
                {
                    var input = Body<FieldDiscoverySubmitInput>();
                    if (input.Evidence is not { Length: 0 }) Deny(400, "validation_error");
                    input = input with { Evidence = photos.Select(x => new FieldDiscoveryPhotoInput(x.FileId, x.ChecksumSha256, null, null, x.CapturedAt)).ToArray() };
                    outcome = await SubmitPointSourceCoreAsync(actor, project, point.Id, input, Version(source.RowVersion), token, transport);
                }
                else
                {
                    object input = payload.Action switch
                    {
                        "assess" => Body<FieldPointAssessmentInput>(),
                        "start" or "finish" => Body<FieldPointExecutionInput>(),
                        "submit" => Body<FieldPointResultInput>(),
                        "incident" => Body<FieldPointIncidentInput>(),
                        _ => throw new ArgumentException("Unsupported point action.")
                    };
                    if (input is FieldPointAssessmentInput assessment)
                    {
                        if (assessment.Photos is not { Length: 0 } || assessment.Source?.Evidence is not { Length: 0 }) Deny(400, "validation_error");
                        input = assessment with { Photos = photos.ToArray() };
                    }
                    if (input is FieldPointResultInput result)
                    {
                        if (result.Photos is not { Length: 0 }) Deny(400, "validation_error");
                        var pinned = await db.Set<FieldRepairPointEvidence>().AsNoTracking().Where(x => x.EntryId == point.LatestAssessmentId && x.PointId == point.Id).ToArrayAsync(token);
                        input = result with { Photos = PhotoInputs(pinned).Concat(photos).ToArray() };
                    }
                    if (input is FieldPointIncidentInput incident)
                    {
                        if (incident.Photos is not { Length: 0 }) Deny(400, "validation_error");
                        input = incident with { Photos = photos.ToArray() };
                    }
                    if (payload.Action == "start")
                    {
                        var assessed = await PointAssessmentAsync(point, token);
                        var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == proof.SnapshotId && x.ProjectId == project, token);
                        using var document = JsonDocument.Parse(snapshot.SnapshotJson);
                        var pin = document.RootElement.GetProperty(OfflineFieldPointProtocol.SnapshotProperty).GetProperty("grants")
                            .EnumerateArray().Single(x => x.GetProperty("grant").GetProperty("id").GetGuid() == assessed.Input.Source.GrantId);
                        transport = transport with { ParentStartOriginPin = pin.GetProperty("parentStartOriginId").GetGuid(), SnapshotExpiresAt = pin.GetProperty("windowExpiresAt").GetDateTimeOffset() };
                    }
                    outcome = await ApplyPointCommandCoreAsync(actor, UserRoleCode.RepairCrew, project, point.Id,
                        new(payload.Action, operation.OriginId, input), command.ExpectedVersion, token, transport);
                }
            }
            if (outcome.Id != operation.EffectId) Deny(409, "offline_effect_identity_mismatch");
            var current = await Points.AsNoTracking().SingleAsync(x => x.Id == payload.PointId && x.ProjectId == project, token);
            var observation = (await FindAsync(project, payload.PointId, false, token))!;
            var representation = await PointViewAsync(current, observation, token);
            return new(outcome.Status, null, outcome.Id, outcome.Id, representation.Version,
                new { point = representation, result = outcome.Value });
        }
        catch (Denied denied) { return new(denied.Result.Status, denied.Result.Code, null, null, null, null); }
        catch (Exception error) when (error is ArgumentException or JsonException)
        { return new(400, "validation_error", null, null, null, null); }
    }
}
