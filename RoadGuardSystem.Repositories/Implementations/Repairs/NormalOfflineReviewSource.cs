using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal static class NormalOfflineReviewSource
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal sealed record Sources(string? Code, RepairFieldTaskBinding? Binding = null, RepairAttemptSubmissionLink? Link = null,
        FieldInspectionSubmission? Submission = null, RepairAttempt? Attempt = null, RepairExecutionStart? Start = null,
        RepairExecutionFinish? Finish = null, NormalOfflineSignedSource.Admission? StartAdmission = null,
        NormalOfflineSignedSource.Admission? FinishAdmission = null, RepairEvidenceReference[]? Evidence = null,
        NormalOfflineReviewedEvidenceFact[]? EvidenceFacts = null, RepairMeasurementAssessment? Assessment = null);

    internal static Task<Sources> ReadAsync(RoadGuardDbContext db, TimeProvider clock, RepairItem item, CancellationToken token)
        => ReadCoreAsync(db, clock, item, false, token);

    internal static Task<Sources> ReadFastTrackAsync(RoadGuardDbContext db, TimeProvider clock, RepairItem item, CancellationToken token, bool reconciled = false)
        => ReadCoreAsync(db, clock, item, true, token, reconciled);

    private static async Task<Sources> ReadCoreAsync(RoadGuardDbContext db, TimeProvider clock, RepairItem item, bool fastTrack, CancellationToken token, bool reconciled = false)
    {
        var mode = fastTrack ? RepairMode.FastTrack : RepairMode.Normal;
        if (item.Mode != mode) return new(fastTrack ? "fast_track_offline_review_not_applicable" : "normal_offline_review_not_applicable");
        if (item.State != RepairItemState.Submitted || item.CurrentReviewId is not null || item.CurrentAttemptId is null ||
            item.CurrentIntakeLinkId is null || item.EffectiveIntakeSubmissionId is null || item.SupersededByItemId is not null)
            return new(fastTrack ? "fast_track_offline_review_not_pending" : "normal_offline_review_not_pending");
        var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.CurrentBindingId && x.ProjectId == item.ProjectId &&
            x.ItemId == item.Id && x.ObligationId == item.ObligationId && x.DefectId == item.DefectId && x.CrewId == item.CrewId && x.Mode == mode, token);
        if (binding is null || !fastTrack && (item.ApprovedBy is null || item.ApprovedPlanHash != binding.PlanHash) || item.ProposalPlanHash != binding.PlanHash ||
            item.ChecklistVersion != binding.ChecklistVersion) return new(fastTrack ? "fast_track_offline_binding_stale" : "normal_plan_not_approved");
        var validTask = await (from task in db.FieldInspectionTasks.AsNoTracking()
                               join assignment in db.FieldInspectionAssignments.AsNoTracking() on binding.AssignmentId equals assignment.Id
                               where task.Id == binding.TaskId && task.ProjectId == item.ProjectId && task.DefectId == item.DefectId && task.RepairItemId == item.Id &&
                                   task.TaskMode == (fastTrack ? "CONDITIONAL_FT" : "NORMAL") && task.Status == RoadGuardSystem.aBusinessObjects.Commons.FieldInspectionTaskStatus.Submitted &&
                                   assignment.FieldInspectionTaskId == task.Id && assignment.AssignedToUserId == binding.CrewId &&
                                   assignment.Status == RoadGuardSystem.aBusinessObjects.Commons.FieldInspectionAssignmentStatus.Active && assignment.EndedAt == null
                               select task.Id).AnyAsync(token);
        if (!validTask || !await db.RepairObligations.AnyAsync(x => x.Id == item.ObligationId && x.Kind == RepairObligationKind.FormalRepair &&
            x.CurrentRepairItemId == item.Id && x.EffectiveResolutionDecisionId == null && x.SafetyResolutionId == null, token)) return new("repair_binding_not_current");
        var link = await db.Set<RepairAttemptSubmissionLink>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.CurrentIntakeLinkId && x.ProjectId == item.ProjectId &&
            x.ItemId == item.Id && x.BindingId == binding.Id && x.AttemptId == item.CurrentAttemptId && x.SubmissionId == item.EffectiveIntakeSubmissionId, token);
        if (link is null) return new("submission_lineage_conflict");
        var submission = await db.Set<FieldInspectionSubmission>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == link.SubmissionId && x.ProjectId == item.ProjectId &&
            x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId && x.OriginalActorId == binding.CrewId &&
            x.RootId == link.FormalRootSubmissionId && x.ContentHash == link.SubmissionContentHash, token);
        if (submission is null || await db.Set<FieldInspectionSubmission>().AnyAsync(x => x.RootId == link.FormalRootSubmissionId && x.Revision > submission.Revision, token)) return new("submission_lineage_conflict");
        var attempt = await db.Set<RepairAttempt>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == link.AttemptId && x.ItemId == item.Id && x.ProjectId == item.ProjectId &&
            x.ObligationId == item.ObligationId && x.DefectId == item.DefectId && x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId && x.CrewId == binding.CrewId, token);
        var start = await db.Set<RepairExecutionStart>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.CurrentExecutionStartId && x.ProjectId == item.ProjectId &&
            x.ItemId == item.Id && x.BindingId == binding.Id && x.OriginalActorId == binding.CrewId && x.FirstStartId == submission.StartOriginId, token);
        var finish = await db.Set<RepairExecutionFinish>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == link.ExecutionFinishId && x.Id == item.CurrentExecutionFinishId &&
            x.ProjectId == item.ProjectId && x.ItemId == item.Id && x.BindingId == binding.Id && x.OriginalActorId == binding.CrewId, token);
        if (attempt is null || !attempt.Performed || start is null || finish is null || finish.ExecutionStartId != start.Id ||
            (reconciled
                ? attempt.StartedAt != start.VerifiedOriginalAt || attempt.FinishedAt != finish.VerifiedOriginalAt || attempt.TimeProvenance != finish.TimeProvenance ||
                    start.TimeProvenance != RepairTimeProvenance.Uncertain && finish.TimeProvenance != RepairTimeProvenance.Uncertain
                : attempt.TimeProvenance != RepairTimeProvenance.Uncertain || attempt.StartedAt is not null || attempt.FinishedAt is not null ||
                    start.TimeProvenance != RepairTimeProvenance.Uncertain || finish.TimeProvenance != RepairTimeProvenance.Uncertain ||
                    start.VerifiedOriginalAt is not null || finish.VerifiedOriginalAt is not null))
            return new(fastTrack ? "fast_track_offline_execution_source_required" : "normal_offline_execution_source_required");
        var startProof = await NormalOfflineSignedSource.ReadAsync(db, binding, start.Id, start.OriginId, start.OperationOriginId, start.ContentHash, "REPAIR_EXECUTION_START", token, fastTrack);
        var finishProof = await NormalOfflineSignedSource.ReadAsync(db, binding, finish.Id, finish.OriginId, finish.OperationOriginId, finish.ContentHash, "REPAIR_EXECUTION_FINISH", token, fastTrack);
        var onlineStart = reconciled && await FastTrackOnlineExecutionSource.ExistsAsync(db, binding, start.Id, start.OriginId,
            start.OperationOriginId, start.ContentHash, "REPAIR_EXECUTION_START", start.TimeProvenance, start.VerifiedOriginalAt, start.ServerReceivedAt, token);
        var onlineFinish = reconciled && await FastTrackOnlineExecutionSource.ExistsAsync(db, binding, finish.Id, finish.OriginId,
            finish.OperationOriginId, finish.ContentHash, "REPAIR_EXECUTION_FINISH", finish.TimeProvenance, finish.VerifiedOriginalAt, finish.ServerReceivedAt, token);
        if ((startProof is null || start.TimeProvenance != RepairTimeProvenance.Uncertain || start.VerifiedOriginalAt is not null) && !onlineStart ||
            (finishProof is null || finish.TimeProvenance != RepairTimeProvenance.Uncertain || finish.VerifiedOriginalAt is not null) && !onlineFinish)
            return new(fastTrack ? "fast_track_offline_signed_source_required" : "normal_offline_signed_source_required");
        var now = clock.GetUtcNow();
        var effectiveStart = reconciled ? start.VerifiedOriginalAt ?? start.ClaimedAt : start.ClaimedAt;
        var effectiveFinish = reconciled ? finish.VerifiedOriginalAt ?? finish.ClaimedAt : finish.ClaimedAt;
        if (effectiveFinish < effectiveStart || effectiveStart > start.ServerReceivedAt || effectiveFinish > finish.ServerReceivedAt ||
            start.ServerReceivedAt > finish.ServerReceivedAt || finish.ServerReceivedAt > submission.ServerReceivedAt)
            return new(fastTrack ? "fast_track_offline_time_declaration_conflict" : "normal_offline_time_declaration_conflict");
        var reasons = JsonSerializer.Deserialize<string[]>(submission.MissingReasonsJson, Json);
        var payload = JsonSerializer.Deserialize<RepairFieldSubmissionData>(submission.PayloadJson, Json);
        var standardReadiness = reasons is ["AFTER_ATTEMPT_BINDING_UNAVAILABLE"];
        var fastTrackOfflineBatch = fastTrack && reconciled && startProof?.FastTrackAuthorityId is { } authorityId &&
            finishProof?.FastTrackAuthorityId == authorityId && startProof.BatchId == finishProof.BatchId;
        var fastTrackOfflineReadiness = fastTrackOfflineBatch && reasons is { Length: 2 } &&
            reasons.Contains("AFTER_ATTEMPT_BINDING_UNAVAILABLE") && reasons.Contains("AFTER_CAPTURE_PROVENANCE_INSUFFICIENT");
        if ((!standardReadiness && !fastTrackOfflineReadiness) || payload is null ||
            payload.CaptureType != "REPAIR_CLAIM" || payload.Repaired != true || payload.StartOriginId != submission.StartOriginId || payload.OriginId != submission.OriginId)
            return new("repair_review_source_insufficient");
        var assessment = await db.Set<RepairMeasurementAssessment>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == start.AssessmentId && x.ItemId == item.Id &&
            x.ProjectId == item.ProjectId && x.BindingId == binding.Id && x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId &&
            x.OriginalActorId == binding.CrewId && x.FirstStartId == start.FirstStartId && x.ContentHash == start.AssessmentContentHash, token);
        if (assessment is null) return new("repair_assessment_not_ready");
        var links = await db.Set<FieldInspectionEvidenceLink>().AsNoTracking().Where(x => x.SubmissionId == submission.Id).ToArrayAsync(token);
        if (payload.Evidence is null || payload.Evidence.Length != links.Length || links.Select(x => x.CaptureOriginId).Distinct().Count() != links.Length)
            return new("repair_review_evidence_source_conflict");
        var evidence = new List<RepairEvidenceReference>(); var facts = new List<NormalOfflineReviewedEvidenceFact>();
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), clock);
        foreach (var declared in payload.Evidence)
        {
            var source = links.SingleOrDefault(x => x.CaptureOriginId == declared.CaptureOriginId);
            // P1 signs the capture before upload. The scoped FIELD link records the subsequently assigned file.
            var resolved = fastTrackOfflineBatch && declared.FileId is null ? declared with { FileId = source?.FileId } : declared;
            if (source is null || source.ProjectId != item.ProjectId || source.TaskId != binding.TaskId || source.AssignmentId != binding.AssignmentId ||
                source.FileId is null || source.FileId != resolved.FileId || source.Purpose != declared.Purpose ||
                !string.Equals(source.DeclaredChecksum, declared.ChecksumSha256, StringComparison.OrdinalIgnoreCase)) return new("repair_review_evidence_source_conflict");
            try
            {
                var file = await field.ValidateRepairEvidenceInTransactionAsync(binding.TaskId, resolved, binding.CrewId, token);
                using var capture = JsonDocument.Parse(source.CaptureFactsJson);
                var capturedVersion = capture.RootElement.TryGetProperty("fileVersion", out var v) ? v.GetString() : null;
                if (file.FileId != source.FileId || file.Checksum != source.DeclaredChecksum || file.MediaType != source.MediaType || file.FileVersion != capturedVersion ||
                    declared.Purpose == "AFTER" && (declared.AttemptChecklist != "POST_REPAIR_CAPTURE" || declared.CapturedAt is null ||
                        declared.CapturedAt < effectiveFinish || declared.CapturedAt > now)) return new("repair_review_evidence_source_conflict");
                facts.Add(new(source.Id, source.CaptureOriginId, file.FileId, file.FileVersion, file.Checksum, declared.Purpose, declared.CapturedAt));
                if (declared.Purpose is "BEFORE" or "AFTER")
                {
                    var reuse = declared.Purpose == "BEFORE" ? await db.Set<FieldInspectionEvidenceReuseDecision>().Where(x => x.TaskId == binding.TaskId && x.FileId == file.FileId && x.FileChecksum == file.Checksum)
                        .OrderByDescending(x => x.OccurredAt).Select(x => (Guid?)x.Id).FirstOrDefaultAsync(token) : null;
                    evidence.Add(new(file.FileId, file.FileVersion, file.Checksum, declared.Purpose == "AFTER" ? RepairEvidencePurpose.After : RepairEvidencePurpose.Before,
                        true, true, "FIELD", source.Id, declared.CapturedAt, reuse, reuse is not null));
                }
            }
            catch (RepairFieldCoreRejectedException error) { return new(error.Code ?? "repair_review_evidence_not_ready"); }
        }
        if (!evidence.Any(x => x.Purpose == RepairEvidencePurpose.After)) return new("repair_review_after_evidence_required");
        return new(null, binding, link, submission, attempt, start, finish, startProof, finishProof, evidence.ToArray(), facts.ToArray(), assessment);
    }
}
