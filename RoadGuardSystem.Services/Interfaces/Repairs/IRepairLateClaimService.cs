using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Services.Repairs;

public interface IRepairLateClaimService
{
    Task<RepairWorkflowResult> CreateAsync(RepairLateClaimScope scope, RepairLateClaimCreateInput input, string? key, CancellationToken ct);
    Task<RepairWorkflowResult> SubmitAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimSubmitInput input, string? key, string? etag, CancellationToken ct);
    Task<RepairWorkflowResult> DecideAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimDecisionInput input, string? key, string? etag, CancellationToken ct);
    Task<RepairWorkflowResult> ReadAsync(RepairLateClaimScope scope, Guid? claim, Guid? afterId, int limit, string? state, CancellationToken ct);
}
