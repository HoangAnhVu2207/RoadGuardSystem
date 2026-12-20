using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository : IRepairAssignmentTransactionAdapter
{
    public async Task<RepairWorkflowResult> AssignInTransactionAsync(RepairItemAssignCommand command, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Composed NORMAL assignment requires its caller-owned transaction.");
        try
        {
            await CurrentProducerAuthority(command.ActorId, command.Role, UserRoleCode.ProjectManager, command.ProjectId, token);
            await GuardItemResource(command.ProjectId, command.PackageId, command.ItemId, token);
            var effect = await AssignItemCoreAsync(command, clock.GetUtcNow(), token);
            return new(201, Value: effect.Value, Version: effect.Version);
        }
        catch (Denied denial) { return denial.Result; }
    }
}
