using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    private async Task<FastTrackOfflineAuthority> PrepareFastTrackOfflineAuthorityAsync(OfflineFastTrackSnapshotRequest request,
        RepairItem item, RepairFieldTaskBinding binding, RepairPolicyRevision? policy, RoadCoverageResolution coverage,
        CancellationToken token)
    {
        var task = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == binding.TaskId, token);
        if (item.Mode != RepairMode.FastTrack || item.State != RepairItemState.Assigned || item.CurrentBindingId != binding.Id ||
            item.CurrentAssessmentId is not null || item.CurrentExecutionStartId is not null || item.CurrentExecutionFinishId is not null ||
            task.TaskMode != "CONDITIONAL_FT" || task.FieldDiscoveryId is not null ||
            task.Status is not (FieldInspectionTaskStatus.NewAssigned or FieldInspectionTaskStatus.Accepted or FieldInspectionTaskStatus.InProgress))
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_not_applicable");
        var policyHash = binding.PolicyContentHash;
        if (policy is null || policy.IsRevoked || policy.PublishedAt > request.IssuedAt ||
            policy.Measurements.Count == 0 || policyHash is null || policyHash != RepairFtEligibility.PolicyHash(policy) ||
            policy.ChecklistVersion != binding.ChecklistVersion || item.ChecklistVersion != binding.ChecklistVersion ||
            item.ProposalPlanHash != binding.PlanHash)
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_policy_unavailable");
        if (!coverage.PermitsExecution || coverage.Mapping is not { } mapping ||
            mapping.LocationVersion != binding.LocationVersion)
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_coverage_unavailable");

        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleOrDefaultAsync(row =>
            row.Id == binding.AuthorizationId && row.ProjectId == item.ProjectId && row.DefectId == item.DefectId &&
            row.TaskId == task.Id && row.AssignmentId == binding.AssignmentId && row.CrewId == binding.CrewId &&
            row.PolicyRevisionId == policy.Id && row.LocationVersion == binding.LocationVersion &&
            row.Permission == RepairTaskMode.ConditionalFastTrack, token);
        if (authorization is null || authorization.IssuedAt > request.IssuedAt)
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_authority_not_activated");
        var entitlementEndsAt = authorization.ExpiresAt is { } currentExpiry && currentExpiry < mapping.ApplicableToUtc
            ? currentExpiry : mapping.ApplicableToUtc;
        var executionExpiresAt = FastTrackOfflineAuthority.ExecutionDeadline(request.IssuedAt, task.DueAt, entitlementEndsAt);
        if (executionExpiresAt <= request.IssuedAt)
            throw new OfflineAdmissionRejectedException(409, "fast_track_offline_execution_expired");
        return new(authorization.Id, item.ProjectId, request.SnapshotId, binding.TaskId, item.Id, binding.Id,
            binding.AssignmentId, binding.CrewId, request.DeviceRegistrationId, policy.Id, policyHash, binding.ChecklistVersion,
            binding.LocationVersion, mapping.Id, RoadCoverageResolver.Hash(mapping), request.IssuedAt, executionExpiresAt,
            FastTrackOfflineAuthority.SyncDeadline(executionExpiresAt));
    }
}
