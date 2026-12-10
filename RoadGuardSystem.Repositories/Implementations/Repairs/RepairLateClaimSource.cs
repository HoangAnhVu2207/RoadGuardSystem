using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

// A retained failed declaration is evidence of authorship, never evidence of execution permission or UTC.
internal static class RepairLateClaimSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Signed(OfflineOperationBinding Binding, OfflineOperationAdmission Admission,
        OfflineOperationData Operation, OfflineDeviceRegistration Device, OfflineSignedBatchData Batch,
        DateTimeOffset BatchReceivedAt);
    internal sealed record Sources(RepairLateClaimSourceView View, Signed Start, Signed? Finish,
        FastTrackOfflineAuthority? Authority = null, Signed? Report = null);

    internal static async Task<Sources?> ReadAsync(RoadGuardDbContext db, RepairFieldTaskBinding task,
        Guid origin, Guid? finishOrigin, CancellationToken token)
    {
        var start = await SignedAsync(db, task, origin, "REPAIR_EXECUTION_START", token);
        if (start?.Operation.Repair?.Start is not { } input) return null;
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == task.AuthorizationId && x.ProjectId == task.ProjectId && x.DefectId == task.DefectId && x.TaskId == task.TaskId &&
            x.AssignmentId == task.AssignmentId && x.CrewId == task.CrewId && x.PolicyRevisionId == task.PolicyRevisionId &&
            x.LocationVersion == task.LocationVersion, token);
        var assessment = await db.Set<RepairMeasurementAssessment>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == input.AssessmentId && x.ItemId == task.ItemId && x.BindingId == task.Id && x.ProjectId == task.ProjectId &&
            x.TaskId == task.TaskId && x.AssignmentId == task.AssignmentId && x.OriginalActorId == task.CrewId &&
            x.FirstStartId == input.FieldFirstStartId, token);
        FastTrackOfflineAuthority? authority;
        try { authority = await FastTrackOfflineAuthority.ReadAsync(db, task.ProjectId, start.Binding.SnapshotId, token); }
        catch (Exception ex) when (ex is OfflineAdmissionRejectedException or JsonException) { return null; }
        if (authority is not null)
            return await ReadP1Async(db, task, start, finishOrigin, input, authorization, assessment, authority, token);

        if (authorization?.VerifiedStartedAt is not { } from || authorization.ExpiresAt is not { } to ||
            authorization.TimeProvenance == RepairTimeProvenance.Uncertain || authorization.FirstStartOriginId != input.FieldFirstStartId ||
            assessment is null ||
            !await db.Set<FieldTaskStartOrigin>().AnyAsync(x => x.Id == input.FieldFirstStartId && x.ProjectId == task.ProjectId &&
                x.TaskId == task.TaskId && x.AssignmentId == task.AssignmentId && x.OriginalActorId == task.CrewId &&
                x.VerifiedOriginalAt == from && x.ContentHash == authorization.FirstStartPayloadHash, token) ||
            !await HasExpiredStartAsync(db, start, to, token) ||
            await db.Set<FieldInspectionOperationOrigin>().AnyAsync(x => x.ProjectId == task.ProjectId && x.OriginId == origin, token) ||
            await db.Set<RepairExecutionStart>().AnyAsync(x => x.Id == start.Binding.EffectId, token)) return null;
        var view = new RepairLateClaimSourceView(start.Binding.Id, start.Admission.BatchId, start.Admission.Id,
            origin, start.Binding.EffectId, start.Binding.CorePayloadHash, start.Device.Id, authorization.Id,
            assessment.Id, from, to, input.ClaimedAt, start.Binding.FirstServerReceivedAt);
        Signed? finish = null;
        if (finishOrigin is { } finishId)
        {
            finish = await SignedAsync(db, task, finishId, "REPAIR_EXECUTION_FINISH", token);
            if (finish?.Operation.Repair?.Finish is not { } ending || ending.ExecutionStartId != start.Binding.EffectId ||
                finish.Device.Id != start.Device.Id || !await DependsOnAsync(db, task, finish, origin, token) ||
                !await db.Set<OfflineOperationResult>().AnyAsync(x => x.AdmissionId == finish.Admission.Id &&
                    x.BatchId == finish.Admission.BatchId && x.ProjectId == task.ProjectId && x.OriginId == finishId &&
                    x.State == "PENDING_DEPENDENCY" && x.Code == "dependency_not_committed" && !x.DurableAck, token) ||
                await db.Set<FieldInspectionOperationOrigin>().AnyAsync(x => x.ProjectId == task.ProjectId && x.OriginId == finishId, token)) return null;
            view = view with
            {
                FinishOriginId = finishId,
                FinishEffectId = finish.Binding.EffectId,
                FinishContentHash = finish.Binding.CorePayloadHash,
                FinishBatchId = finish.Admission.BatchId,
                FinishAdmissionId = finish.Admission.Id,
                ClaimedFinishAt = ending.ClaimedAt
            };
        }
        return new(view, start, finish);
    }

    private static async Task<Sources?> ReadP1Async(RoadGuardDbContext db, RepairFieldTaskBinding task, Signed start,
        Guid? finishOrigin, RepairExecutionStartData input, RepairExecutionAuthorization? authorization,
        RepairMeasurementAssessment? assessment, FastTrackOfflineAuthority authority, CancellationToken token)
    {
        // The Late Claim SQL guard pins the stored expiry code. The marker and reevaluated window identify P1.
        if (authority.AuthorityId != task.AuthorizationId || authority.ItemId != task.ItemId || authority.BindingId != task.Id ||
            authority.PolicyRevisionId != task.PolicyRevisionId ||
            authority.PolicyContentHash != task.PolicyContentHash || authority.ChecklistVersion != task.ChecklistVersion ||
            authority.LocationVersion != task.LocationVersion || !MatchesAuthority(start, authority) ||
            authorization?.Permission != RepairTaskMode.ConditionalFastTrack ||
            authorization.FirstStartOriginId != input.FieldFirstStartId || assessment is null ||
            !await db.Set<FieldTaskStartOrigin>().AnyAsync(x => x.Id == input.FieldFirstStartId && x.ProjectId == task.ProjectId &&
                x.TaskId == task.TaskId && x.AssignmentId == task.AssignmentId && x.OriginalActorId == task.CrewId &&
                x.ContentHash == authorization.FirstStartPayloadHash, token) ||
            !await HasP1ResultAsync(db, start, "CONFLICT", OfflineAdmissionRejectedException.FastTrackExpiryCode, token,
                OfflineAdmissionRejectedException.FastTrackExpiryOnlyOutcome) ||
            await db.Set<RepairExecutionStart>().AnyAsync(x => x.Id == start.Binding.EffectId, token)) return null;

        var endings = start.Batch.Operations.Where(x => x is { Kind: "REPAIR_EXECUTION_FINISH" }).ToArray();
        var reports = start.Batch.Operations.Where(x => x is { Kind: "FIELD_SUBMISSION" }).ToArray();
        if (endings.Length != 1 || reports.Length != 1 || finishOrigin is { } supplied && supplied != endings[0].OriginId) return null;
        var finish = await SignedAsync(db, task, endings[0].OriginId, "REPAIR_EXECUTION_FINISH", token, start.Admission.BatchId);
        var report = await SignedAsync(db, task, reports[0].OriginId, "FIELD_SUBMISSION", token, start.Admission.BatchId);
        if (finish?.Operation.Repair?.Finish is not { } ending || ending.ExecutionStartId != start.Binding.EffectId ||
            !finish.Operation.Dependencies.Contains(start.Operation.OriginId) || !MatchesAuthority(finish, authority) ||
            report?.Operation.FieldSubmission is not { CaptureType: "REPAIR_CLAIM", Repaired: true } submission ||
            submission.StartOriginId != input.FieldFirstStartId || !report.Operation.Dependencies.Contains(finish.Operation.OriginId) ||
            !MatchesAuthority(report, authority) ||
            !await HasP1ResultAsync(db, finish, "PENDING_DEPENDENCY", "dependency_not_committed", token) ||
            !await HasP1ResultAsync(db, report, "PENDING_DEPENDENCY", "dependency_not_committed", token) ||
            FastTrackOfflineWindow.Evaluate(authority.IssuedAt, authority.ExecutionExpiresAt, authority.SyncDueAt,
                start.BatchReceivedAt, input.ClaimedAt, ending.ClaimedAt, ReadTime(start), ReadTime(finish)) !=
                    FastTrackOfflineWindow.SyncDeadlineExceeded) return null;

        var view = new RepairLateClaimSourceView(start.Binding.Id, start.Admission.BatchId, start.Admission.Id,
            start.Operation.OriginId, start.Binding.EffectId, start.Binding.CorePayloadHash, start.Device.Id, authorization.Id,
            assessment.Id, authority.IssuedAt, authority.ExecutionExpiresAt, input.ClaimedAt, start.Binding.FirstServerReceivedAt);
        if (finishOrigin is null) return new(view, start, null, authority, report);
        return new(view with
        {
            FinishOriginId = finish.Operation.OriginId,
            FinishEffectId = finish.Binding.EffectId,
            FinishContentHash = finish.Binding.CorePayloadHash,
            FinishBatchId = finish.Admission.BatchId,
            FinishAdmissionId = finish.Admission.Id,
            ClaimedFinishAt = ending.ClaimedAt
        }, start, finish, authority, report);
    }

    private static bool MatchesAuthority(Signed source, FastTrackOfflineAuthority authority)
    {
        if (source.Admission.GrantId is not null || source.Admission.CurrentImporterId != authority.CrewId ||
            source.Admission.ImporterRole != UserRoleCode.RepairCrew || source.Device.Id != authority.DeviceRegistrationId ||
            source.Binding.SnapshotId != authority.SnapshotId) return false;
        using var scope = JsonDocument.Parse(source.Admission.ScopeFactsJson);
        return scope.RootElement.TryGetProperty("fastTrackOfflineAuthorityId", out var id) && id.ValueKind == JsonValueKind.String &&
            id.TryGetGuid(out var scopeId) && scopeId == authority.AuthorityId;
    }

    private static OfflineTimeAssessment? ReadTime(Signed source)
    {
        using var scope = JsonDocument.Parse(source.Admission.ScopeFactsJson);
        return scope.RootElement.TryGetProperty("timeAssessment", out var value) &&
            value.Deserialize<OfflineTimeAssessment>(Json) is { OriginalTimeVerified: false } time &&
            time.AdmissionId == source.Admission.Id && time.SignedObservation == source.Operation.TimeObservation
            ? time : null;
    }

    private static async Task<bool> HasP1ResultAsync(RoadGuardDbContext db, Signed source, string state,
        string code, CancellationToken token, string? outcome = null)
    {
        var results = db.Set<OfflineOperationResult>().Where(x => x.ProjectId == source.Binding.ProjectId &&
            x.OriginId == source.Binding.OriginId);
        return !await db.Set<FieldInspectionOperationOrigin>().AnyAsync(x => x.ProjectId == source.Binding.ProjectId &&
                x.OriginId == source.Binding.OriginId, token) && !await results.AnyAsync(x => x.DurableAck, token) &&
            await results.AnyAsync(x => x.AdmissionId == source.Admission.Id && x.BatchId == source.Admission.BatchId &&
                x.State == state && x.Code == code && !x.DurableAck && (outcome == null || x.OutcomeJson == outcome), token);
    }

    internal static bool MatchesSignedAfter(Guid admissionId, Guid bindingId, RepairFieldEvidenceData declared,
        OfflineEvidenceCaptureReference capture, RepairLateClaimEvidenceInput claim) =>
        capture.AdmissionId == admissionId && capture.BindingId == bindingId && capture.GrantId is null &&
        capture.Purpose == "AFTER" && declared.Purpose == "AFTER" && declared.FileId is null &&
        declared.AttemptChecklist == "POST_REPAIR_CAPTURE" && capture.CaptureOriginId == declared.CaptureOriginId &&
        capture.FileId == claim.FileId && capture.MediaType == declared.MediaType &&
        capture.Checksum == declared.ChecksumSha256 && string.Equals(capture.Checksum, claim.ChecksumSha256, StringComparison.OrdinalIgnoreCase) &&
        capture.DeclaredCapturedAt == declared.CapturedAt && declared.CapturedAt == claim.CapturedAt;

    private static async Task<bool> HasExpiredStartAsync(RoadGuardDbContext db, Signed start,
        DateTimeOffset expiry, CancellationToken token)
    {
        var results = db.Set<OfflineOperationResult>().Where(x => x.ProjectId == start.Binding.ProjectId &&
            x.OriginId == start.Binding.OriginId);
        if (await results.AnyAsync(x => x.DurableAck, token)) return false;
        var failed = results.Where(x => x.AdmissionId == start.Admission.Id && x.BatchId == start.Admission.BatchId &&
            x.State == "CONFLICT" && x.Code == OfflineAdmissionRejectedException.FastTrackExpiryCode &&
            !x.DurableAck && x.RecordedAt >= expiry);
        if (start.Binding.FirstServerReceivedAt >= expiry && start.Admission.AdmittedAt >= expiry)
            return await failed.AnyAsync(token);

        return start.Admission.GrantId is null && await failed.AnyAsync(
            x => x.OutcomeJson == OfflineAdmissionRejectedException.FastTrackExpiryOnlyOutcome, token);
    }

    private static async Task<bool> DependsOnAsync(RoadGuardDbContext db, RepairFieldTaskBinding task,
        Signed finish, Guid start, CancellationToken token)
    {
        var pending = new Queue<Guid>(finish.Operation.Dependencies ?? []);
        var seen = new HashSet<Guid>();
        while (pending.TryDequeue(out var id) && seen.Count < 200)
        {
            if (id == start) return true;
            if (!seen.Add(id)) continue;
            var row = await db.Set<OfflineOperationBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.ProjectId == task.ProjectId && x.OriginId == id && x.TaskId == task.TaskId &&
                x.AssignmentId == task.AssignmentId && x.OriginalActorId == task.CrewId &&
                x.SourceDeviceRegistrationId == finish.Device.Id, token);
            if (row is null || Digest(row.EnvelopeJson) != row.EnvelopeHash) continue;
            var operation = JsonSerializer.Deserialize<OfflineOperationData>(row.EnvelopeJson, Json);
            foreach (var dependency in operation?.Dependencies ?? []) pending.Enqueue(dependency);
        }
        return false;
    }

    private static async Task<Signed?> SignedAsync(RoadGuardDbContext db, RepairFieldTaskBinding task,
        Guid origin, string kind, CancellationToken token, Guid? exactBatchId = null)
    {
        Guid? resourceId = kind == "FIELD_SUBMISSION" ? null : task.ItemId;
        var binding = await db.Set<OfflineOperationBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == task.ProjectId && x.OriginId == origin, token);
        if (binding is null || binding.Kind != kind || binding.EffectId != origin || binding.RepairResourceId != resourceId ||
            binding.TaskId != task.TaskId || binding.AssignmentId != task.AssignmentId || binding.OriginalActorId != task.CrewId ||
            Digest(binding.EnvelopeJson) != binding.EnvelopeHash) return null;
        var rows = await (from admission in db.Set<OfflineOperationAdmission>().AsNoTracking()
                          join batch in db.Set<OfflineSyncBatch>().AsNoTracking() on admission.BatchId equals batch.Id
                          join source in db.Set<OfflineDeviceRegistration>().AsNoTracking() on batch.SourceDeviceRegistrationId equals source.Id
                          join snapshot in db.Set<OfflineTaskSnapshot>().AsNoTracking() on binding.SnapshotId equals snapshot.Id
                          where admission.BindingId == binding.Id && admission.ProjectId == task.ProjectId &&
                              (exactBatchId == null || admission.BatchId == exactBatchId) &&
                              batch.ProjectId == task.ProjectId && batch.CurrentImporterId == admission.CurrentImporterId && batch.GrantId == admission.GrantId &&
                              source.Id == binding.SourceDeviceRegistrationId && source.ProjectId == task.ProjectId && source.ActorId == task.CrewId &&
                              snapshot.ProjectId == task.ProjectId && snapshot.TaskId == task.TaskId && snapshot.AssignmentId == task.AssignmentId &&
                              snapshot.OriginalActorId == task.CrewId && snapshot.DeviceRegistrationId == source.Id
                          orderby admission.AdmittedAt, admission.Id
                          select new { admission, batch, source, snapshot }).ToArrayAsync(token);
        foreach (var row in rows)
        {
            try
            {
                var batch = row.batch;
                if (batch.AttachedPayloadJson is null || Digest(batch.AttachedPayloadJson) != batch.AttachedPayloadHash ||
                    Digest(batch.SignedDescriptorJson) != batch.ContentHash || Digest(row.snapshot.SnapshotJson) != row.snapshot.ContentHash ||
                    row.source.RoleSnapshot != UserRoleCode.RepairCrew) continue;
                using var snapshot = JsonDocument.Parse(row.snapshot.SnapshotJson);
                var pin = snapshot.RootElement.GetProperty("repair");
                if (pin.GetProperty("itemId").GetGuid() != task.ItemId || pin.GetProperty("taskId").GetGuid() != task.TaskId ||
                    pin.GetProperty("assignmentId").GetGuid() != task.AssignmentId || pin.GetProperty("crewId").GetGuid() != task.CrewId ||
                    pin.GetProperty("bindingId").GetGuid() != task.Id || pin.GetProperty("locationVersion").GetString() != task.LocationVersion ||
                    pin.GetProperty("authorizationId").GetGuid() != task.AuthorizationId ||
                    pin.GetProperty("policyRevisionId").GetGuid() != task.PolicyRevisionId || pin.GetProperty("policyContentHash").GetString() != task.PolicyContentHash)
                    continue;
                var operation = JsonSerializer.Deserialize<OfflineOperationData>(binding.EnvelopeJson, Json);
                if (operation is null || operation.SchemaVersion is not (1 or 2) || operation.Kind != kind || operation.OriginId != origin ||
                    operation.EffectId != binding.EffectId || operation.OriginalActorId != task.CrewId || operation.SourceDeviceId != row.source.DeviceId ||
                    operation.TaskId != task.TaskId || operation.AssignmentId != task.AssignmentId || operation.SnapshotId != row.snapshot.Id ||
                    operation.TaskVersion != row.snapshot.TaskVersion || operation.CorePayloadHash != binding.CorePayloadHash ||
                    operation.Repair?.ResourceId != resourceId) continue;
                var core = operation switch
                {
                    { Kind: "REPAIR_EXECUTION_START", Repair: { Start: { } start, Action: "execution-start" } }
                        when start.OriginId == origin && (start.DeviceId is null || start.DeviceId == row.source.DeviceId)
                        => RepairCommandCoreHash.ExecutionStart(task.TaskId, task.ItemId, task.CrewId, start),
                    { Kind: "REPAIR_EXECUTION_FINISH", Repair: { Finish: { } finish, Action: "execution-finish" } }
                        when finish.OriginId == origin && (finish.DeviceId is null || finish.DeviceId == row.source.DeviceId)
                        => RepairCommandCoreHash.ExecutionFinish(task.TaskId, task.ItemId, task.CrewId, finish),
                    { Kind: "FIELD_SUBMISSION", FieldSubmission: { } submission }
                        when submission.OriginId == origin && submission.DeviceId == row.source.DeviceId
                        => Digest(JsonSerializer.Serialize(new { id = task.TaskId, input = submission, operation.OriginalActorId }, Json)),
                    _ => null
                };
                if (core != binding.CorePayloadHash) continue;
                OfflinePackageAuthentication.VerifyClaim(Encoding.UTF8.GetBytes(batch.SignedDescriptorJson), batch.SourceSignature, row.source.SigningPublicKey);
                var attached = JsonSerializer.Deserialize<OfflineSignedBatchData>(batch.AttachedPayloadJson, Json);
                if (attached is null || attached.BatchId != batch.SourceBatchId || attached.SourceDeviceRegistrationId != row.source.Id ||
                    attached.Signature != batch.SourceSignature || attached.Operations is null || attached.Operations.Count(x => x is not null &&
                        x.OriginId == origin && Digest(JsonSerializer.Serialize(x, Json)) == binding.EnvelopeHash) != 1) continue;
                using var document = JsonDocument.Parse(batch.SignedDescriptorJson); var manifest = document.RootElement;
                if (manifest.GetProperty("projectId").GetGuid() != task.ProjectId || manifest.GetProperty("sourceBatchId").GetGuid() != batch.SourceBatchId ||
                    manifest.GetProperty("sourceDeviceRegistrationId").GetGuid() != row.source.Id ||
                    manifest.GetProperty("items").EnumerateArray().Count(x => x.GetProperty("originId").GetGuid() == origin &&
                        x.GetProperty("effectId").GetGuid() == binding.EffectId && x.GetProperty("kind").GetString() == kind &&
                        x.GetProperty("corePayloadHash").GetString() == core && x.GetProperty("envelopeHash").GetString() == binding.EnvelopeHash &&
                        x.GetProperty("taskId").GetGuid() == task.TaskId && x.GetProperty("assignmentId").GetGuid() == task.AssignmentId &&
                        x.GetProperty("snapshotId").GetGuid() == row.snapshot.Id &&
                        (x.GetProperty("repairResourceId").ValueKind == JsonValueKind.Null
                            ? (Guid?)null : x.GetProperty("repairResourceId").GetGuid()) == resourceId) != 1) continue;
                return new(binding, row.admission, operation, row.source, attached, batch.ReceivedAt);
            }
            catch (Exception ex) when (ex is JsonException or CryptographicException or ArgumentException or InvalidOperationException or KeyNotFoundException or FormatException) { }
        }
        return null;
    }

    internal static string Digest(string value) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();
}
