using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    internal async Task<RepairWorkflowResult> GuardLateClaimAsync(RepairLateClaimScope scope, bool currentBinding, CancellationToken token)
    {
        try
        {
            await CurrentProducerAuthority(scope.ActorId, scope.Role, scope.Role, scope.ProjectId, token);
            await GuardItemResource(scope.ProjectId, scope.PackageId, scope.ItemId, token, originalCrew: scope.Role == UserRoleCode.RepairCrew);
            var item = await db.RepairItems.AsNoTracking().SingleAsync(x => x.Id == scope.ItemId, token);
            var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.ItemId == item.Id && x.TaskId == scope.TaskId && x.ProjectId == item.ProjectId, token);
            if (binding is null || scope.Role == UserRoleCode.RepairCrew && binding.CrewId != scope.ActorId) Deny(404, "not_found");
            if (scope.Role == UserRoleCode.ProjectManager)
                await GuardDutyAssignee(scope.ActorId, scope.ProjectId, scope.TaskId, DeadlineClockKind.ProjectManagerReview, token);
            if (currentBinding)
            {
                if (!await db.Projects.AnyAsync(x => x.Id == item.ProjectId && x.Status == ProjectStatus.Active, token))
                    Deny(409, "project_not_active");
                await GuardExecutionResource(binding.CrewId, item.ProjectId, scope.PackageId, item.Id, scope.TaskId, token);
                await CurrentProducerAuthority(binding.CrewId, UserRoleCode.RepairCrew, UserRoleCode.RepairCrew, item.ProjectId, token);
                if (item.Mode != RepairMode.FastTrack || item.State != RepairItemState.Assigned || item.CurrentBindingId != binding.Id ||
                    item.CurrentExecutionStartId is not null || item.CurrentAttemptId is not null) Deny(409, "late_claim_binding_not_current");
                if (!await db.FieldInspectionTasks.AnyAsync(x => x.Id == scope.TaskId && x.Status == FieldInspectionTaskStatus.InProgress, token))
                    Deny(409, "late_claim_binding_not_current");
                if (await IsDelegatedDiscoveryTaskAsync(db, item.ProjectId, scope.TaskId, token)) Deny(409, "field_observation_online_start_required");
            }
            return new(200, Value: binding);
        }
        catch (Denied rejected) { return rejected.Result; }
    }
}
