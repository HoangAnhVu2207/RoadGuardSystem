using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineWorkflowRepository
{
    private sealed record FastTrackBatch(FastTrackOfflineAuthority Authority, OfflineOperationData Assessment,
        OfflineOperationData Start, OfflineOperationData Finish, OfflineOperationData Report);

    private async Task<FastTrackBatch?> ReadFastTrackBatchAsync(Guid projectId, Guid registrationId,
        OfflineOperationData[] operations, bool handover, CancellationToken token)
    {
        FastTrackOfflineAuthority? authority = null;
        foreach (var snapshotId in operations.Select(op => op.SnapshotId).Distinct())
        {
            var candidate = await FastTrackOfflineAuthority.ReadAsync(db, projectId, snapshotId, token);
            if (candidate is null) continue;
            if (authority is not null) throw FastTrackChainInvalid();
            authority = candidate;
        }
        if (authority is null) return null;
        if (handover || authority.DeviceRegistrationId != registrationId ||
            operations.Any(op => op.SnapshotId != authority.SnapshotId || op.TaskId != authority.TaskId ||
                op.AssignmentId != authority.AssignmentId || op.OriginalActorId != authority.CrewId ||
                op.Repair is { } repair && repair.ResourceId != authority.ItemId))
            throw FastTrackChainInvalid();

        // The staging order also gives time evaluation the retained START observation before FINISH.
        var runs = operations.SkipWhile(op => op.Kind is "FIELD_ACCEPT" or "FIELD_START").ToArray();
        if (runs is not [{ Kind: "REPAIR_ASSESSMENT" } assessment, { Kind: "REPAIR_EXECUTION_START" } start,
            { Kind: "REPAIR_EXECUTION_FINISH" } finish, { Kind: "FIELD_SUBMISSION" } report] ||
            operations.Length is < 4 or > 6 || operations.Length == 6 &&
                (operations[0].Kind != "FIELD_ACCEPT" || operations[1].Kind != "FIELD_START") ||
            !start.Dependencies.Contains(assessment.OriginId) || !finish.Dependencies.Contains(start.OriginId) ||
            !report.Dependencies.Contains(finish.OriginId) ||
            assessment.Repair?.Assessment is null || start.Repair?.Start is null || finish.Repair?.Finish is null ||
            start.Repair.Start.AssessmentId != assessment.EffectId ||
            finish.Repair.Finish.ExecutionStartId != start.EffectId ||
            start.Repair.Start.FieldFirstStartId != assessment.Repair.Assessment.FieldFirstStartId ||
            start.TimeObservation?.AnchorId != finish.TimeObservation?.AnchorId ||
            report.FieldSubmission is not { CaptureType: "REPAIR_CLAIM", Repaired: true, ParentSubmissionId: null } claim ||
            claim.StartOriginId != start.Repair.Start.FieldFirstStartId ||
            !CaptureDeclarations(assessment).Any(capture => capture is { Purpose: "BEFORE", FileId: null }) ||
            !CaptureDeclarations(report).Any(capture => capture is { Purpose: "AFTER", FileId: null }) ||
            CaptureDeclarations(assessment).Any(capture => capture is null || capture.FileId.HasValue ||
                capture.Purpose is not ("BEFORE" or "MEASUREMENT")) ||
            CaptureDeclarations(report).Any(capture => capture is null || capture.FileId.HasValue ||
                capture.Purpose is not ("AFTER" or "MEASUREMENT")) ||
            CaptureDeclarations(assessment).Select(capture => capture.CaptureOriginId)
                .Intersect(CaptureDeclarations(report).Select(capture => capture.CaptureOriginId)).Any() ||
            CaptureDeclarations(assessment).Any(capture => capture.Purpose == "BEFORE" &&
                (capture.CapturedAt is null || capture.CapturedAt < authority.IssuedAt ||
                 capture.CapturedAt > start.Repair.Start.ClaimedAt)) ||
            CaptureDeclarations(report).Any(capture => capture.Purpose == "AFTER" &&
                (capture.CapturedAt < finish.Repair.Finish.ClaimedAt || capture.CapturedAt is null ||
                 capture.AttemptChecklist != "POST_REPAIR_CAPTURE")))
            throw FastTrackChainInvalid();

        if (operations.Length >= 5 && operations[operations.Length - 5] is { Kind: "FIELD_START" } fieldStart &&
            (fieldStart.EffectId != claim.StartOriginId || !assessment.Dependencies.Contains(fieldStart.OriginId) ||
             operations.Length == 6 && !fieldStart.Dependencies.Contains(operations[0].OriginId)))
            throw FastTrackChainInvalid();
        if (operations.Length == 5 && operations[0].Kind == "FIELD_ACCEPT")
            throw FastTrackChainInvalid();
        foreach (var operation in operations.Where(op => op.Repair is null))
        {
            var body = FieldBody(operation);
            var hash = Digest(JsonSerializer.Serialize(new
            {
                id = operation.TaskId,
                input = body,
                operation.OriginalActorId
            }, Json));
            if (body is null || operation.CorePayloadHash != hash)
                throw FastTrackChainInvalid();
        }
        return new(authority, assessment, start, finish, report);
    }

    private static OfflineFastTrackIntakeFact? FastTrackIntake(FastTrackOfflineAuthority? authority, OfflineSyncBatch batch) =>
        authority is null ? null : new(authority.AuthorityId, batch.ReceivedAt, authority.SyncDueAt, batch.ReceivedAt.AddHours(24));

    private static OfflineAdmissionRejectedException FastTrackChainInvalid() =>
        new(409, "fast_track_offline_batch_invalid");

    private static string? EvaluateFastTrackBatch(FastTrackBatch group, StagedBatch staged) =>
        FastTrackOfflineWindow.Evaluate(group.Authority.IssuedAt, group.Authority.ExecutionExpiresAt,
            group.Authority.SyncDueAt, staged.Batch.ReceivedAt, group.Start.Repair!.Start!.ClaimedAt,
            group.Finish.Repair!.Finish!.ClaimedAt, TimeAssessment(staged.Admissions[group.Start.OriginId]),
            TimeAssessment(staged.Admissions[group.Finish.OriginId]));

    private static OfflineTimeAssessment? TimeAssessment(OfflineOperationAdmission admission)
    {
        using var scope = JsonDocument.Parse(admission.ScopeFactsJson);
        return scope.RootElement.TryGetProperty("timeAssessment", out var time)
            ? time.Deserialize<OfflineTimeAssessment>(Json) : null;
    }

    private async Task GuardFastTrackCurrentAsync(FastTrackBatch group, StagedBatch staged, CancellationToken token)
    {
        var grant = group.Authority;
        var dueAt = await db.FieldInspectionTasks.AsNoTracking().Where(task => task.Id == grant.TaskId &&
            task.ProjectId == grant.ProjectId && task.RepairItemId == grant.ItemId && task.TaskMode == "CONDITIONAL_FT" &&
            task.Status != FieldInspectionTaskStatus.Cancelled && task.Status != FieldInspectionTaskStatus.Rejected)
            .Select(task => (DateTimeOffset?)task.DueAt).SingleOrDefaultAsync(token);
        if (!dueAt.HasValue || !await db.RepairItems.AsNoTracking().AnyAsync(item => item.Id == grant.ItemId &&
            item.ProjectId == grant.ProjectId && item.CurrentBindingId == grant.BindingId && item.SupersededByItemId == null, token) ||
            !await db.FieldInspectionAssignments.AsNoTracking().AnyAsync(assignment => assignment.Id == grant.AssignmentId &&
                assignment.FieldInspectionTaskId == grant.TaskId && assignment.AssignedToUserId == grant.CrewId &&
                assignment.Status == FieldInspectionAssignmentStatus.Active && assignment.EndedAt == null, token))
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_assignment_conflict");
        if (!await db.Set<RepairPolicyRevision>().AsNoTracking().AnyAsync(policy => policy.Id == grant.PolicyRevisionId &&
                policy.ProjectId == grant.ProjectId && !policy.Revocations.Any(), token))
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_authority_revoked");
        // Legacy grants used the current task deadline. New grants use the immutable start deadline in the snapshot.
        if (grant.TaskDueAt is null && (group.Finish.Repair!.Finish!.ClaimedAt >= dueAt.Value ||
            TimeAssessment(staged.Admissions[group.Finish.OriginId])?.EstimatedAt >= dueAt.Value))
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_execution_expired");
    }

    private async Task GuardFastTrackApplicationAsync(StagedBatch staged, CancellationToken token)
    {
        if (staged.FastTrack is not { } group) return;
        await GuardFastTrackCurrentAsync(group, staged, token);
        var windowError = EvaluateFastTrackBatch(group, staged);
        if (windowError is not null && windowError != FastTrackOfflineWindow.SyncDeadlineExceeded)
            throw new OfflineAdmissionRejectedException(409, windowError);
        if (CaptureDeclarations(group.Report).Any(capture => capture.CapturedAt > staged.Batch.ReceivedAt))
            throw FastTrackChainInvalid();
        await RequireFastTrackImagesAsync(group, staged, token);
    }

    private async Task RequireFastTrackImagesAsync(FastTrackBatch group, StagedBatch staged, CancellationToken token)
    {
        var uploadDueAt = staged.Batch.ReceivedAt.AddHours(24);
        var operations = new[] { group.Assessment, group.Report };
        foreach (var operation in operations)
        {
            var admission = staged.Admissions[operation.OriginId];
            if (clock.GetUtcNow() >= uploadDueAt)
            {
                foreach (var declaration in CaptureDeclarations(operation))
                {
                    var completedInTime = await (from capture in db.Set<OfflineEvidenceCaptureReference>().AsNoTracking()
                                                 join file in db.Files.AsNoTracking() on capture.FileId equals (Guid?)file.Id
                                                 join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
                                                 join audit in db.AuditLogs.AsNoTracking() on upload.Id equals audit.EntityId
                                                 where upload.SupersededByUploadId == null && capture.ProjectId == staged.Batch.ProjectId && capture.TaskId == operation.TaskId &&
                                                       capture.CaptureOriginId == declaration.CaptureOriginId &&
                                                       capture.OriginalActorId == operation.OriginalActorId && capture.Checksum == declaration.ChecksumSha256 &&
                                                       audit.EntityType == "UploadSession" && audit.EventType == "upload_verification_requested" &&
                                                       audit.OccurredAtUtc >= staged.Batch.ReceivedAt && audit.OccurredAtUtc < uploadDueAt
                                                 select upload.Id).AnyAsync(token);
                    if (!completedInTime)
                        throw new OfflineAdmissionRejectedException(409, "fast_track_offline_evidence_deadline_exceeded");
                }
            }
            await RequireUploadedEvidenceAsync(staged.Batch.ProjectId, admission, operation, token);
        }
    }
}
