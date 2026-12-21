using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Services.Inspections;

public interface IFieldRepairPointService
{
    Task<RepairWorkflowResult> PublishPolicySetAsync(Guid actor, UserRoleCode role, Guid project,
        FieldPolicySetPublishInput input, string? key, CancellationToken token);
    Task<RepairWorkflowResult> ListPolicySetsAsync(Guid actor, UserRoleCode role, Guid project,
        string? state, string? search, Guid? afterId, int limit, CancellationToken token);
    Task<RepairWorkflowResult> ReadPolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid policySetId, CancellationToken token);
    Task<RepairWorkflowResult> RevokePolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid policySetId,
        FieldPolicySetRevokeInput input, string? key, string? etag, CancellationToken token);
    Task<RepairWorkflowResult> ReadPolicyAsync(Guid actor, UserRoleCode role, Guid project, Guid? parentTaskId,
        string? state, int limit, string? cursor, CancellationToken token);
    Task<RepairWorkflowResult> CorrectSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointSourceCorrectionInput input, string? key, string? pointEtag, CancellationToken token);
    Task<RepairWorkflowResult> HistoryAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        Guid? afterEntryId, CancellationToken token);
    Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task, CancellationToken token);
    Task<RepairWorkflowResult> GrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string? key, string? parentEtag, CancellationToken token);
    Task<RepairWorkflowResult> ExecuteAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointCommand command, string? key, string? etag, CancellationToken token);
    Task<RepairWorkflowResult> SubmitSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string? key, string? sourceEtag, CancellationToken token);
    Task<RepairWorkflowResult> RecordAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldRepairPointCreateDto input, string? key, string? parentEtag, CancellationToken token);
    Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTaskId, string? state, int limit, string? cursor, CancellationToken token);
}
