using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    private async Task GuardFastTrackOfflineIntakeAsync(RepairItem item, RepairFieldTaskBinding task,
        RepairExecutionStart start, RepairExecutionFinish? finish, FieldInspectionSubmission submission, CancellationToken token)
    {
        var snapshotId = await db.Set<OfflineOperationBinding>().AsNoTracking().Where(binding =>
            binding.ProjectId == item.ProjectId && binding.OriginId == start.OriginId && binding.TaskId == task.TaskId &&
            binding.EffectId == start.Id).Select(binding => (Guid?)binding.SnapshotId).SingleOrDefaultAsync(token);
        if (snapshotId is null) return;
        FastTrackOfflineAuthority? grant = null;
        try { grant = await FastTrackOfflineAuthority.ReadAsync(db, item.ProjectId, snapshotId.Value, token); }
        catch (OfflineAdmissionRejectedException error) { Deny(error.Status, error.Code); }
        if (grant is null) return;
        if (finish is null || grant.BindingId != task.Id || grant.ItemId != item.Id || grant.AuthorityId != task.AuthorizationId ||
            grant.PolicyRevisionId != task.PolicyRevisionId || grant.LocationVersion != task.LocationVersion)
            Deny(409, "fast_track_offline_authority_revoked");
        var startProof = await NormalOfflineSignedSource.ReadAsync(db, task, start.Id, start.OriginId, start.OperationOriginId,
            start.ContentHash, "REPAIR_EXECUTION_START", token, fastTrack: true);
        var finishProof = await NormalOfflineSignedSource.ReadAsync(db, task, finish.Id, finish.OriginId, finish.OperationOriginId,
            finish.ContentHash, "REPAIR_EXECUTION_FINISH", token, fastTrack: true);
        if (startProof is not { Mode: "DIRECT_SYNC", State: "COMMITTED" } || finishProof is not { Mode: "DIRECT_SYNC", State: "COMMITTED" } ||
            startProof.FastTrackAuthorityId != grant.AuthorityId || finishProof.FastTrackAuthorityId != grant.AuthorityId ||
            startProof.BatchId != finishProof.BatchId ||
            await NormalOfflineSignedSource.ReadCommittedBatchMemberAsync(db, task, startProof, grant.AuthorityId,
                "FIELD_SUBMISSION", submission.Id, submission.OriginId, submission.OperationOriginId, submission.ContentHash, token) is null)
            Deny(409, "fast_track_offline_authority_source_invalid");
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().Include(row => row.Measurements).Include(row => row.Revocations)
            .SingleOrDefaultAsync(row => row.Id == grant.PolicyRevisionId && row.ProjectId == item.ProjectId, token);
        if (policy is null || policy.IsRevoked || policy.ChecklistVersion != grant.ChecklistVersion ||
            RepairFtEligibility.PolicyHash(policy) != grant.PolicyContentHash)
            Deny(409, "fast_track_offline_authority_revoked");
        var obligation = await db.RepairObligations.AsNoTracking().Include(row => row.Scope)
            .SingleAsync(row => row.Id == item.ObligationId, token);
        var responsibility = await ObligationResponsibilityScope.ResolveAsync(db, obligation.Id, obligation.ProjectId, token);
        var coverage = await RoadCoverageResolver.Resolve(db, responsibility, obligation.Scope, grant.IssuedAt, token);
        if (!coverage.PermitsExecution || coverage.Mapping is not { } mapping || mapping.Id != grant.CoverageMappingId ||
            RoadCoverageResolver.Hash(mapping) != grant.CoverageSourceHash)
            Deny(409, "fast_track_offline_coverage_unavailable");
    }
}
