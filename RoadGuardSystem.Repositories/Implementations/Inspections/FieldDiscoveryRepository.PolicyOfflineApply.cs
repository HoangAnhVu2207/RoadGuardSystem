using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private sealed record PolicyOfflineRecord(Guid ClientObservationId, Guid AssignmentId, int FlowVersion, string SubjectKind);
    private async Task<OfflinePointEffect> ApplyPolicyInTransactionAsync(OfflinePointCoreCommand command, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Admitted transaction required.");
        var operation = command.Operation;
        var validator = new OfflineAdmissionValidator(db, clock);
        var proof = await validator.ValidatePointAsync(operation, command.ProjectId,
            new(command.CallerId, command.CallerRole, operation.OriginalActorId, command.Admission.GrantId is null ? "SYNC" : "HANDOVER",
                false, command.Admission.GrantId, command.Admission.AdmissionId), token);
        if (proof.AdmissionId != command.Admission.AdmissionId || proof.EffectId != operation.EffectId ||
            proof.CorePayloadHash != operation.CorePayloadHash)
            throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");
        var payload = operation.Point!; var actor = operation.OriginalActorId; var project = command.ProjectId;
        var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == proof.SnapshotId && x.ProjectId == project, token);
        using var document = JsonDocument.Parse(snapshot.SnapshotJson);
        var authority = document.RootElement.GetProperty(OfflineFieldPolicyPointProtocol.SnapshotProperty);
        Guid? GuidPin(string name) => authority.GetProperty(name).ValueKind == JsonValueKind.Null ? null : authority.GetProperty(name).GetGuid();
        DateTimeOffset? DatePin(string name) => authority.GetProperty(name).ValueKind == JsonValueKind.Null ? null : authority.GetProperty(name).GetDateTimeOffset();
        var transport = new PolicyPointTransport(proof.AdmissionId, operation.EffectId, proof.CorePayloadHash, command.CallerId,
            payload.OccurredAt, GuidPin("parentStartOriginId"), DatePin("windowExpiresAt"), GuidPin("policySetRevisionId"));
        T Body<T>() => payload.Body.Deserialize<T>(PointWireJson) ?? throw new ArgumentException("Typed policy point body required.");
        try
        {
            if (!await HasAuthorityAsync(db, actor, UserRoleCode.RepairCrew, project, clock.GetUtcNow(), token))
                Deny(403, "access_forbidden");
            var (parent, _) = await CrewParentAsync(actor, project, operation.TaskId, operation.AssignmentId, token);
            if (!await db.Projects.AnyAsync(x => x.Id == project && x.Status == ProjectStatus.Active, token)) Deny(409, "project_not_active");
            Mutation outcome;
            if (payload.Action == "record")
            {
                var input = Body<PolicyOfflineRecord>();
                if (input.FlowVersion != 3 || input.ClientObservationId != payload.PointId || input.AssignmentId != operation.AssignmentId)
                    Deny(400, "validation_error");
                outcome = await RecordPolicyPointCoreAsync(actor, project, operation.TaskId,
                    new(input.ClientObservationId, input.AssignmentId, input.SubjectKind), command.ExpectedVersion, token, transport);
                var recorded = await PolicyPointAsync(project, payload.PointId, token);
                if (recorded.PolicySetId != transport.PolicySetPin ||
                    recorded.AssignmentMode != authority.GetProperty("assignmentMode").GetString()) Deny(409, "point_snapshot_policy_changed");
            }
            else
            {
                var point = await PolicyPointAsync(project, payload.PointId, token);
                if (point.ParentTaskId != operation.TaskId || point.AssignmentId != operation.AssignmentId || point.CrewId != actor)
                    Deny(403, "access_forbidden");
                RequireVersion(command.ExpectedVersion, point.RowVersion);
                if (point.PolicySetId != transport.PolicySetPin ||
                    point.AssignmentMode != authority.GetProperty("assignmentMode").GetString()) Deny(409, "point_snapshot_policy_changed");
                var photos = new List<FieldPointPhotoInput>();
                foreach (var capture in payload.Captures)
                {
                    var declaration = OfflinePointCaptures.Declarations(operation).Single(x => x.CaptureOriginId == capture.CaptureOriginId);
                    var admitted = await validator.ResolveDeclaredEvidenceAsync(project, parent.Id, proof.AdmissionId, actor, declaration, token);
                    if (admitted is null) Deny(409, "evidence_verification_pending");
                    var purpose = capture.Purpose switch
                    {
                        "BEFORE" => FieldPointEvidencePurpose.Before,
                        "MEASUREMENT" => FieldPointEvidencePurpose.Measurement,
                        _ => FieldPointEvidencePurpose.After
                    };
                    var actual = await VerifiedPolicyNativePhotoAsync(point, admitted.FileId, purpose, token);
                    if (actual is null) Deny(409, "evidence_scope_mismatch");
                    photos.Add(new(actual.FileId, capture.CaptureOriginId, capture.Purpose, actual.Checksum, actual.Version,
                        capture.CapturedAt, capture.Facts));
                }
                if (payload.Action == "source")
                {
                    var input = Body<FieldDiscoverySubmitInput>();
                    if (input.Evidence is { Length: > 0 } || input.GrantId is not null) Deny(400, "validation_error");
                    input = input with
                    {
                        Evidence = photos.Select(x => new FieldDiscoveryPhotoInput(x.FileId,
                        x.ChecksumSha256, null, null, x.CapturedAt)).ToArray()
                    };
                    var source = point.SourceId is Guid sid ? await FindAsync(project, sid, true, token) : null;
                    if (source is null) Deny(409, "assigned_point_uses_existing_defect");
                    outcome = await SubmitPolicyPointSourceCoreAsync(actor, project, point.Id, input, Version(source.RowVersion), token, transport);
                }
                else
                {
                    object input = payload.Action switch
                    {
                        "assess" => Body<FieldPointAssessmentRequest>(),
                        "start" or "finish" => Body<FieldPointExecutionInput>(),
                        "submit" => Body<FieldPointResultInput>(),
                        "incident" => Body<FieldPointIncidentInput>(),
                        "normal-referral" => Body<FieldPolicyNormalReferralInput>(),
                        _ => throw new ArgumentException("Finite policy action required.")
                    };
                    if (input is FieldPointAssessmentRequest assessment)
                    {
                        if (assessment.Source is not null || assessment.PolicyFacts is null || assessment.Photos is not { Length: 0 })
                            Deny(400, "validation_error");
                        input = new FieldPolicyPointAssessmentInput(assessment.OriginId, assessment.PolicyFacts, photos.ToArray());
                    }
                    else if (input is FieldPointResultInput result)
                    {
                        if (result.Photos is not { Length: 0 }) Deny(400, "validation_error");
                        var assessmentPin = await PolicyAssessmentAsync(point, token);
                        input = result with { Photos = assessmentPin.Stored.Photos.Concat(photos).ToArray() };
                    }
                    else if (input is FieldPointIncidentInput incident)
                    {
                        if (incident.Photos is not { Length: 0 }) Deny(400, "validation_error");
                        input = incident with { Photos = photos.ToArray() };
                    }
                    else if (input is FieldPolicyNormalReferralInput referral && referral.SubjectVersion.Version == "ASSESSMENT_SUBJECT")
                    {
                        var assessed = await PolicyAssessmentAsync(point, token);
                        if (referral.AssessmentId != assessed.Entry.Id || !operation.Dependencies.Contains(assessed.Entry.OriginId) ||
                            referral.SubjectVersion.Kind != assessed.Stored.SubjectVersion.Kind || referral.SubjectVersion.Id != assessed.Stored.SubjectVersion.Id)
                            Deny(409, "point_dependency_mismatch");
                        input = referral with { SubjectVersion = assessed.Stored.SubjectVersion };
                    }
                    outcome = await ApplyPolicyPointAsync(actor, UserRoleCode.RepairCrew, project, point.Id,
                        new(payload.Action, operation.OriginId, input), command.ExpectedVersion, token, transport);
                }
            }
            return new(outcome.Status, null, outcome.Id, operation.EffectId, outcome.Version, outcome.Value);
        }
        catch (Denied denial) { throw new OfflineAdmissionRejectedException(denial.Result.Status, denial.Result.Code ?? "validation_error"); }
    }
}
