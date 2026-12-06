using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Services.Inspections;

public interface IFieldDiscoveryService
{
    Task<RepairWorkflowResult> CreateDraftAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryDraftInput input, string? key, CancellationToken token);
    Task<RepairWorkflowResult> CreateGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string? key, CancellationToken token);
    Task<RepairWorkflowResult> RevokeGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task, Guid grant,
        FieldDiscoveryRevokeInput input, string? key, string? version, CancellationToken token);
    Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        CancellationToken token);
    Task<RepairWorkflowResult> SubmitAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoverySubmitInput input, string? key, string? version, CancellationToken token);
    Task<RepairWorkflowResult> DecideAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoveryDecisionInput input, string? key, string? version, CancellationToken token);
    Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid? observation,
        Guid? afterId, int limit, string? state, CancellationToken token);
}
