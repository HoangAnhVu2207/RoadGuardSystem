using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Repairs;

namespace RoadGuardSystem.Services.Implementations.Repairs;

public sealed class NormalDispatchService(INormalDispatchRepository repository, IProjectScopeGuard scope) : INormalDispatchService
{
    public Task<RepairWorkflowResult> ListAsync(Guid actor, UserRoleCode role, Guid project, Guid? afterGroupId, int limit, CancellationToken token)
        => Scoped(actor, role, project, () => repository.ListAsync(actor, role, project, afterGroupId, limit, token));
    public Task<RepairWorkflowResult> LotAsync(LotCommand command, CancellationToken token)
    {
        bool writes = command.Action is "submit" or "revise" or "approve" or "return" or "dispatch";
        var allowed = command.Action switch
        {
            "options" or "list" or "detail" or "reconcile" => command.Role is UserRoleCode.ProjectManager or UserRoleCode.Supervisor,
            "approve" or "return" => command.Role == UserRoleCode.Supervisor,
            _ => command.Role == UserRoleCode.ProjectManager
        };
        if (!allowed) return Task.FromResult(new RepairWorkflowResult(403, "access_forbidden"));
        return Scoped(command.Actor, command.Role, command.Project, () => repository.LotAsync(command, token),
            writes ? command.Key : null, writes && command.LotId.HasValue ? command.Version : null, writes);
    }
    private async Task<RepairWorkflowResult> Scoped(Guid actor, UserRoleCode role, Guid project,
        Func<Task<RepairWorkflowResult>> apply, string? key = null, string? version = null, bool writes = false)
    {
        if (actor == Guid.Empty || project == Guid.Empty) return new(400, "validation_error");
        if (writes && (string.IsNullOrWhiteSpace(key) || version is not null && string.IsNullOrWhiteSpace(version)))
            return new(428, "precondition_required");
        if (key is not null && (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ','))) return new(400, "validation_error");
        if (version is not null && (version.Length is < 2 or > 128 || version.Any(c => c is < '!' or > '~' or ',')))
            return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project) is null) return new(403, "access_forbidden");
        return await apply();
    }
    public Task<RepairWorkflowResult> CandidatesAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token)
        => Scoped(actor, role, project, () => repository.CandidatesAsync(actor, role, project, token));
    public Task<RepairWorkflowResult> ContextAsync(Guid actor, UserRoleCode role, Guid project, Guid packageId, Guid itemId,
        NormalGroupingContextInput input, string key, string itemVersion, CancellationToken token)
        => Scoped(actor, role, project, () => repository.ContextAsync(actor, role, project, packageId, itemId, input, key, itemVersion, token), key, itemVersion, true);
    public Task<RepairWorkflowResult> CreateAsync(Guid actor, UserRoleCode role, Guid project, NormalGroupCreateInput input, string key, CancellationToken token)
        => Scoped(actor, role, project, () => repository.CreateAsync(actor, role, project, input, key, token), key, writes: true);
    public Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, CancellationToken token)
        => Scoped(actor, role, project, () => repository.ReadAsync(actor, role, project, groupId, token));
    public Task<RepairWorkflowResult> CloseAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, NormalGroupCloseInput input,
        string key, string version, CancellationToken token)
        => Scoped(actor, role, project, () => repository.CloseAsync(actor, role, project, groupId, input, key, version, token), key, version, true);
    public Task<RepairWorkflowResult> DispatchAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, NormalGroupDispatchInput input,
        string key, string version, CancellationToken token)
        => Scoped(actor, role, project, () => repository.DispatchAsync(actor, role, project, groupId, input, key, version, token), key, version, true);
    public Task<RepairWorkflowResult> DispatchProgressAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, Guid intent, CancellationToken token)
        => Scoped(actor, role, project, () => repository.DispatchProgressAsync(actor, role, project, groupId, intent, token));
}
