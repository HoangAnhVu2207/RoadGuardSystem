using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

// Retrospective result review, not an execution grant or original-time verification.
internal static class FastTrackOfflineReviewSource
{
    internal sealed record Sources(string? Code, NormalOfflineReviewSource.Sources? Execution = null,
        RepairExecutionAuthorization? Authorization = null, RepairEligibilityAssessment? Eligibility = null,
        Guid? CoverageMappingId = null);

    internal static async Task<Sources> ReadAsync(RoadGuardDbContext db, TimeProvider clock, RepairItem item, CancellationToken token, bool reconciled = false)
    {
        if (item.Mode != RepairMode.FastTrack) return new("fast_track_offline_review_not_applicable");
        var source = await NormalOfflineReviewSource.ReadFastTrackAsync(db, clock, item, token, reconciled);
        if (source.Code is not null) return new(source.Code);
        var binding = source.Binding!; var start = source.Start!; var finish = source.Finish!;
        foreach (var value in new[] {
            await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId, start.Id, start.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, start.ContentHash, token),
            await OfflineTimeAssessmentReadback.ReadAsync(db, item.ProjectId, finish.Id, finish.OriginId, binding.CrewId, binding.TaskId, binding.AssignmentId, finish.ContentHash, token) })
            if (value?.Status is "CONTRADICTORY" or "SOURCE_INVALID") return new("fast_track_offline_time_metadata_conflict");
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == binding.AuthorizationId && x.ProjectId == item.ProjectId && x.DefectId == item.DefectId &&
            x.TaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId && x.CrewId == binding.CrewId &&
            x.PolicyRevisionId == binding.PolicyRevisionId && x.LocationVersion == binding.LocationVersion, token);
        if (authorization?.VerifiedStartedAt is not { } from || authorization.ExpiresAt is not { } to ||
            authorization.TimeProvenance == RepairTimeProvenance.Uncertain || authorization.FirstStartOriginId != start.FirstStartId ||
            source.Attempt!.AuthorizationId != authorization.Id)
            return new("fast_track_offline_authority_source_invalid");
        // Preserves the original admission window; no backdating, extension or inference of physical time.
        if (reconciled ? FastTrackTimeReconciler.Evaluate(from, to, start, finish).Status is not ("ADMISSIONS_IN_WINDOW" or "FINISH_RECEIVED_AFTER_WINDOW") :
            !FastTrackOfflineAdmissionWindow.Contains(from, to, start.ServerReceivedAt, finish.ServerReceivedAt, start.ClaimedAt, finish.ClaimedAt))
            return new("fast_track_offline_original_window_conflict");
        var day = DateOnly.FromDateTime(clock.GetUtcNow().UtcDateTime);
        if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(binding.CrewId, UserRoleCode.RepairCrew, token) ||
            !await db.ProjectMembers.AsNoTracking().AnyAsync(x => x.ProjectId == item.ProjectId && x.UserId == binding.CrewId &&
                x.RoleCode == UserRoleCode.RepairCrew && x.Status == ProjectMemberStatus.Active && x.ValidFrom <= day && (x.ValidTo == null || x.ValidTo >= day), token))
            return new("repair_binding_not_current");
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(x => x.Measurements).Include(x => x.Revocations)
            .SingleOrDefaultAsync(x => x.Id == binding.PolicyRevisionId && x.ProjectId == item.ProjectId, token);
        if (policy is null || policy.IsRevoked || policy.PublishedAt > start.ServerReceivedAt ||
            RepairFtEligibility.PolicyHash(policy) != binding.PolicyContentHash || policy.ChecklistVersion != binding.ChecklistVersion)
            return new("fast_track_offline_policy_stale");
        var eligibility = await db.Set<RepairEligibilityAssessment>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == start.EligibilityAssessmentId && x.ProjectId == item.ProjectId && x.ItemId == item.Id && x.BindingId == binding.Id &&
            x.AssessmentId == start.AssessmentId && x.PolicyRevisionId == policy.Id && x.PolicyContentHash == binding.PolicyContentHash, token);
        if (eligibility is null || eligibility.RoadHandover != RepairFactState.Confirmed || eligibility.Coverage != RepairFactState.Confirmed ||
            eligibility.MissingReasonsJson != "[]" || eligibility.EvaluatedAt < from || eligibility.EvaluatedAt >= to)
            return new("fast_track_offline_eligibility_source_invalid");
        var obligation = await db.RepairObligations.AsNoTracking().Include(x => x.Scope).SingleAsync(x => x.Id == item.ObligationId, token);
        var responsibleProject = await ObligationResponsibilityScope.ResolveAsync(db, obligation.Id, obligation.ProjectId, token);
        var historical = await RoadCoverageResolver.Resolve(db, responsibleProject, obligation.Scope, start.ServerReceivedAt, token);
        var current = await RoadCoverageResolver.Resolve(db, responsibleProject, obligation.Scope, clock.GetUtcNow(), token);
        if (!historical.PermitsExecution || !current.PermitsExecution || historical.Mapping is null || current.Mapping?.Id != historical.Mapping.Id ||
            eligibility.SourceMapping != "LD07_MAPPING:" + historical.Mapping.Id.ToString("D") ||
            eligibility.SourceFactsHash != RoadCoverageResolver.Hash(historical.Mapping))
            return new("fast_track_offline_coverage_stale");
        return new(null, source, authorization, eligibility, historical.Mapping.Id);
    }
}
