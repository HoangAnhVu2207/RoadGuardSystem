using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Idempotency;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    public Task<RepairWorkflowResult> ListPointGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, token);
            await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
            var read = await ListGrantsAsync(actor, role, project, task, token);
            if (read.Status >= 400) return read;
            var grants = (FieldDiscoveryGrantView[])read.Value!;
            var ids = await db.Set<FieldPointGrantCapability>().AsNoTracking().Where(x => x.ProjectId == project && x.TaskId == task)
                .Select(x => x.GrantId).ToArrayAsync(token);
            var selected = grants.Where(x => ids.Contains(x.Id)).Select(x => new FieldPointGrantView(2, "CONDITIONAL_FT", x)).ToArray();
            await tx.CommitAsync(token); return new RepairWorkflowResult(200, Value: selected);
        });

    public Task<RepairWorkflowResult> CreatePointGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string key, string parentVersion, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.ProjectManager, project, "point.grant", key, new { task, input, parentVersion },
            async ct => { if (await ParentAsync(db, project, task, ct) is null) Deny(404, "not_found"); }, async ct =>
            {
                var parent = (await ParentAsync(db, project, task, ct))!;
                RequireVersion(parentVersion, parent.RowVersion);
                if (input.AssignmentId == Guid.Empty || input.PolicyRevisionId == Guid.Empty || input.SegmentId == Guid.Empty ||
                    input.Scope is null || !HasText(input.RepairPlan, 1000) || input.EndsAt <= input.StartsAt) Deny(400, "validation_error");
                var assignment = await ActiveAssignmentAsync(db, task, ct);
                var now = clock.GetUtcNow();
                if (assignment is null || assignment.Id != input.AssignmentId ||
                    parent.Status is not (FieldInspectionTaskStatus.NewAssigned or FieldInspectionTaskStatus.Accepted or
                        FieldInspectionTaskStatus.InProgress or FieldInspectionTaskStatus.SupplementRequired) ||
                    !await HasAuthorityAsync(db, assignment.AssignedToUserId, UserRoleCode.RepairCrew, project, now, ct))
                    Deny(409, "field_parent_assignment_unavailable");
                if (input.EndsAt <= now || input.StartsAt < assignment.AssignedAt || input.EndsAt > parent.DueAt)
                    Deny(409, "field_grant_time_conflict");
                var policy = await PolicyAsync(project, input.PolicyRevisionId, ct);
                if (policy is null || policy.IsRevoked || policy.PublishedAt > now || RepairWorkflowRepository.DiscoveryMeasurementType(policy) is null ||
                    !await db.DefectTypes.AnyAsync(x => x.Code == policy.DefectTypeCode && x.IsActive, ct)) Deny(409, "policy_unavailable");
                if (await PinnedScopeAsync(project, parent, input.SegmentId, input.Scope, ct) is null) Deny(409, "field_grant_scope_mismatch");
                var grant = new FieldDiscoveryGrant(Guid.NewGuid(), project, task, assignment.Id, assignment.AssignedToUserId, actor,
                    policy.Id, policy.DefectTypeCode, JsonSerializer.Serialize(input.Scope, Json), input.SegmentId, input.RepairPlan.Trim(),
                    input.StartsAt.ToUniversalTime(), input.EndsAt.ToUniversalTime(), now);
                Grants.Add(grant);
                db.Add(new FieldPointGrantCapability(grant.Id, project, task, assignment.Id, assignment.AssignedToUserId, actor, now));
                Audit(actor, now, "field_point_capability_issued", "FieldDiscoveryGrant", grant.Id, grant.RepairPlan,
                    new { grant.Id, parentTaskId = task, assignmentId = assignment.Id, mode = "CONDITIONAL_FT", ruleVersion = 2 });
                await db.SaveChangesAsync(ct);
                return Outcome(grant.Id, 201, Version(grant.RowVersion), new FieldPointGrantView(2, "CONDITIONAL_FT", GrantView(grant, policy)));
            }, token);

    private Task<bool> HasPointCapabilityAsync(FieldRepairPoint point, Guid? grant, CancellationToken token)
        => db.Set<FieldPointGrantCapability>().AnyAsync(x => x.GrantId == grant && x.ProjectId == point.ProjectId &&
            x.TaskId == point.ParentTaskId && x.AssignmentId == point.ParentAssignmentId && x.CrewId == point.CrewId, token);
}
