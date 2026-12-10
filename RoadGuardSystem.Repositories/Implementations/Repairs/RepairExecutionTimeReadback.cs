using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

// Called after item/task authority, within the caller's read transaction. Never repairs historical facts.
internal static class RepairExecutionTimeReadback
{
    internal static async Task<RepairExecutionTimeFact?> ReadAsync(RoadGuardDbContext db, RepairItem item, TimeProvider clock, CancellationToken token)
    {
        var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == item.CurrentBindingId && x.ItemId == item.Id && x.ProjectId == item.ProjectId &&
            x.DefectId == item.DefectId && x.ObligationId == item.ObligationId && x.CrewId == item.CrewId, token);
        if (binding is null) return null;
        var start = await db.Set<RepairExecutionStart>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == item.CurrentExecutionStartId && x.ItemId == item.Id && x.ProjectId == item.ProjectId &&
            x.BindingId == binding.Id && x.OriginalActorId == binding.CrewId, token);
        var finish = await db.Set<RepairExecutionFinish>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == item.CurrentExecutionFinishId && x.ItemId == item.Id && x.ProjectId == item.ProjectId &&
            x.BindingId == binding.Id && x.OriginalActorId == binding.CrewId, token);
        var startAssessment = start is null ? null : await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId,
            start.Id, start.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, start.ContentHash, token);
        var finishAssessment = finish is null ? null : await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId,
            finish.Id, finish.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, finish.ContentHash, token);
        var reasons = new List<string>();
        if (start is null) reasons.Add("START_NOT_RECORDED");
        else if (start.VerifiedOriginalAt is null || start.TimeProvenance == RepairTimeProvenance.Uncertain) reasons.Add("START_ORIGINAL_TIME_UNVERIFIED");
        if (finish is null) reasons.Add("FINISH_NOT_RECORDED");
        else if (finish.VerifiedOriginalAt is null || finish.TimeProvenance == RepairTimeProvenance.Uncertain) reasons.Add("FINISH_ORIGINAL_TIME_UNVERIFIED");
        if (finish is not null && (start is null || finish.ExecutionStartId != start.Id)) reasons.Add("EXECUTION_SOURCE_MISMATCH");
        if (start?.VerifiedOriginalAt is { } from && finish?.VerifiedOriginalAt is { } to && to < from) reasons.Add("EXECUTION_TIME_ORDER_INVALID");
        RepairAttemptTimeSnapshotFact? attempt = null;
        if (item.CurrentAttemptId is { } attemptId && item.EffectiveIntakeSubmissionId is { } submissionId)
        {
            var stored = await (from link in db.Set<RepairAttemptSubmissionLink>().AsNoTracking()
                                join physical in db.Set<RepairAttempt>().AsNoTracking() on link.AttemptId equals physical.Id
                                join submission in db.Set<RoadGuardSystem.BusinessObjects.Inspections.FieldInspectionSubmission>().AsNoTracking() on link.SubmissionId equals submission.Id
                                where link.Id == item.CurrentIntakeLinkId && link.BindingId == binding.Id &&
                                    link.ProjectId == item.ProjectId && link.ItemId == item.Id && link.SubmissionId == submissionId &&
                                    physical.Id == attemptId && physical.ItemId == item.Id && physical.ProjectId == item.ProjectId &&
                                    physical.ObligationId == item.ObligationId && physical.DefectId == item.DefectId &&
                                    physical.TaskId == binding.TaskId && physical.AssignmentId == binding.AssignmentId && physical.CrewId == binding.CrewId &&
                                    submission.ProjectId == item.ProjectId && submission.TaskId == binding.TaskId &&
                                    submission.AssignmentId == binding.AssignmentId && submission.OriginalActorId == binding.CrewId &&
                                    submission.RootId == link.FormalRootSubmissionId && submission.ContentHash == link.SubmissionContentHash
                                select physical).SingleOrDefaultAsync(token);
            if (stored is null) reasons.Add("ATTEMPT_SOURCE_MISMATCH");
            else
            {
                attempt = new(stored.Id, submissionId, stored.StartedAt, stored.FinishedAt, Provenance(stored.TimeProvenance));
                if (stored.StartedAt is null || stored.FinishedAt is null || stored.TimeProvenance == RepairTimeProvenance.Uncertain) reasons.Add("ATTEMPT_TIME_UNVERIFIED");
                else if (stored.StartedAt != start?.VerifiedOriginalAt || stored.FinishedAt != finish?.VerifiedOriginalAt) reasons.Add("ATTEMPT_EXECUTION_TIME_MISMATCH");
            }
        }
        var sync = finish is null ? null : await db.Set<DeadlineClock>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ProjectId == item.ProjectId && x.TargetId == item.Id && x.Kind == DeadlineClockKind.FinishedDataSync &&
            x.OriginEventId == finish.Id && x.OriginAt == finish.VerifiedOriginalAt, token);
        NormalOfflineReviewDecisionFact? currentDecision = null;
        var currentReview = await db.Set<RepairAttemptReview>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == item.CurrentReviewId &&
            x.ProjectId == item.ProjectId && x.ItemId == item.Id && x.BindingId == binding.Id && x.AttemptId == item.CurrentAttemptId &&
            x.IntakeLinkId == item.CurrentIntakeLinkId && x.SubmissionId == item.EffectiveIntakeSubmissionId && x.Decision == "ACCEPT" &&
            db.Set<RepairAttemptSubmissionLink>().Any(link => link.Id == x.IntakeLinkId && link.SubmissionContentHash == x.SubmissionContentHash), token);
        if (currentReview is not null && item.State is RepairItemState.Reviewed or RepairItemState.Confirmed) currentDecision = NormalOfflineReviewDecisionFact.Read(currentReview.AssessmentFactsJson);
        if (currentDecision is not null && (currentDecision.ReviewId != currentReview!.Id || currentDecision.AttemptId != item.CurrentAttemptId ||
            currentDecision.IntakeLinkId != item.CurrentIntakeLinkId || currentDecision.SubmissionId != item.EffectiveIntakeSubmissionId ||
            currentDecision.SubmissionHash != currentReview.SubmissionContentHash || currentDecision.BindingId != binding.Id || currentDecision.ItemId != item.Id))
            currentDecision = null;
        NormalOfflineReviewAvailabilityFact? normal = null;
        FastTrackExecutionTimeFact? fastTrack = null;
        if (item.Mode == RepairMode.Normal)
        {
            var availability = await NormalOfflineReviewSource.ReadAsync(db, clock, item, token);
            normal = new(availability.Code is null, availability.Code is null ? [] : [availability.Code], currentDecision);
        }
        else if (item.Mode == RepairMode.FastTrack)
        {
            var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == binding.AuthorizationId && x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId && x.CrewId == binding.CrewId && x.DefectId == item.DefectId && x.ProjectId == item.ProjectId, token);
            var now = clock.GetUtcNow();
            var window = authorization?.VerifiedStartedAt is not { } began || authorization.ExpiresAt is not { } expiry
                ? "UNPROVEN" : now < began ? "NOT_YET_OPEN" : now >= expiry ? "EXPIRED" : "OPEN";
            var retrospective = await FastTrackOfflineReviewSource.ReadAsync(db, clock, item, token);
            var reconciled = await FastTrackOfflineReviewSource.ReadAsync(db, clock, item, token, reconciled: true);
            var ftDecision = currentReview is not null && item.State is RepairItemState.Reviewed or RepairItemState.Confirmed
                ? FastTrackOfflineReviewDecisionFact.Read(currentReview.AssessmentFactsJson) : null;
            if (ftDecision is not null && (ftDecision.ReviewId != currentReview!.Id || ftDecision.ItemId != item.Id ||
                ftDecision.AttemptId != item.CurrentAttemptId || ftDecision.IntakeLinkId != item.CurrentIntakeLinkId ||
                ftDecision.SubmissionId != item.EffectiveIntakeSubmissionId || ftDecision.SubmissionHash != currentReview.SubmissionContentHash ||
                ftDecision.BindingId != binding.Id)) ftDecision = null;
            fastTrack = new("HYBRID", reasons.Count == 0 ? "TIME_SOURCES_ESTABLISHED" : "INCOMPLETE",
                authorization?.Id, authorization?.VerifiedStartedAt, authorization?.ExpiresAt, window, now,
                new(retrospective.Code is null, retrospective.Code is null ? [] : [retrospective.Code], ftDecision),
                reconciled.Reconciliation ?? (ftDecision?.OfflineAuthority is not null ? ftDecision.TimeReconciliation : null) ??
                FastTrackTimeReconciler.Evaluate(authorization?.VerifiedStartedAt, authorization?.ExpiresAt, start, finish,
                    startAssessment?.Status is "CONTRADICTORY" or "SOURCE_INVALID" || finishAssessment?.Status is "CONTRADICTORY" or "SOURCE_INVALID"),
                new(reconciled.Code is null, reconciled.Code is null ? [] : [reconciled.Code], ftDecision),
                reconciled.AuthorityBatch ?? ftDecision?.OfflineAuthority);
        }
        return new(binding.Id, binding.TaskId, binding.AssignmentId,
            start is null ? null : new(start.Id, start.OriginId, start.OriginalActorId, start.ContentHash, start.ClaimedAt, start.ServerReceivedAt, start.VerifiedOriginalAt, Provenance(start.TimeProvenance), startAssessment, await OfflineTimeAssessmentReadback.ReadSyncAsync(db, item.ProjectId, start.Id, start.OriginId, start.OriginalActorId, binding.TaskId, binding.AssignmentId, start.ContentHash, token)),
            finish is null ? null : new(finish.Id, finish.OriginId, finish.OriginalActorId, finish.ContentHash, finish.ClaimedAt, finish.ServerReceivedAt, finish.VerifiedOriginalAt, Provenance(finish.TimeProvenance), finishAssessment, await OfflineTimeAssessmentReadback.ReadSyncAsync(db, item.ProjectId, finish.Id, finish.OriginId, finish.OriginalActorId, binding.TaskId, binding.AssignmentId, finish.ContentHash, token)),
            attempt, reasons.ToArray(), reasons.Count == 0 ? "NOT_REQUIRED" : reasons.Any(x => x.EndsWith("UNVERIFIED", StringComparison.Ordinal)) ? "NO_SUPPORTED_PROOF_SOURCE" : "SOURCE_NOT_READY",
            sync?.Id, sync?.OriginalDueAt, normal, fastTrack);
    }

    private static string Provenance(RepairTimeProvenance value) => value switch
    {
        RepairTimeProvenance.VerifiedOnline => "VERIFIED_ONLINE",
        RepairTimeProvenance.VerifiedOffline => "VERIFIED_OFFLINE",
        RepairTimeProvenance.Uncertain => "UNCERTAIN",
        _ => "UNKNOWN"
    };
}
