using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Inspections;

namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed class FieldDiscoveryService(IFieldDiscoveryRepository repository, IProjectScopeGuard scopeGuard) : IFieldDiscoveryService
{
    public Task<RepairWorkflowResult> CreateDraftAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryDraftInput input, string? key, CancellationToken token)
        => MutateAsync(actor, role, project, UserRoleCode.RepairCrew, key, null, false,
            (acceptedKey, _) => repository.CreateDraftAsync(actor, role, project, task, input, acceptedKey, token), token);

    public Task<RepairWorkflowResult> CreateGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string? key, CancellationToken token)
        => MutateAsync(actor, role, project, UserRoleCode.ProjectManager, key, null, false,
            (acceptedKey, _) => repository.CreateGrantAsync(actor, role, project, task, input, acceptedKey, token), token);

    public Task<RepairWorkflowResult> RevokeGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task, Guid grant,
        FieldDiscoveryRevokeInput input, string? key, string? version, CancellationToken token)
        => MutateAsync(actor, role, project, UserRoleCode.ProjectManager, key, version, true,
            (acceptedKey, acceptedVersion) => repository.RevokeGrantAsync(actor, role, project, task, grant, input, acceptedKey, acceptedVersion, token), token);

    public Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        CancellationToken token)
        => ReadScopedAsync(actor, role, project, () => repository.ListGrantsAsync(actor, role, project, task, token), token);

    public Task<RepairWorkflowResult> SubmitAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoverySubmitInput input, string? key, string? version, CancellationToken token)
        => MutateAsync(actor, role, project, UserRoleCode.RepairCrew, key, version, true,
            (acceptedKey, acceptedVersion) => repository.SubmitAsync(actor, role, project, observation, input, acceptedKey, acceptedVersion, token), token);

    public Task<RepairWorkflowResult> DecideAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoveryDecisionInput input, string? key, string? version, CancellationToken token)
        => MutateAsync(actor, role, project, UserRoleCode.ProjectManager, key, version, true,
            (acceptedKey, acceptedVersion) => repository.DecideAsync(actor, role, project, observation, input, acceptedKey, acceptedVersion, token), token);

    public Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid? observation,
        Guid? afterId, int limit, string? state, CancellationToken token)
        => ReadScopedAsync(actor, role, project,
            () => repository.ReadDiscoveryAsync(actor, role, project, observation, afterId, limit, state, token), token);

    private async Task<RepairWorkflowResult> MutateAsync(Guid actor, UserRoleCode role, Guid project,
        UserRoleCode requiredRole, string? key, string? etag, bool requiresVersion,
        Func<string, string, Task<RepairWorkflowResult>> execute, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty) return new(400, "validation_error");
        if (role != requiredRole) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || (requiresVersion && string.IsNullOrWhiteSpace(etag)))
            return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(character => character is < '!' or > '~' or ','))
            return new(400, "validation_error");

        var version = string.Empty;
        if (requiresVersion && !TryParseVersion(etag, out version)) return new(400, "validation_error");
        if (await scopeGuard.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return await execute(key, version);
    }

    private async Task<RepairWorkflowResult> ReadScopedAsync(Guid actor, UserRoleCode role, Guid project,
        Func<Task<RepairWorkflowResult>> execute, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty) return new(400, "validation_error");
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        if (await scopeGuard.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return await execute();
    }

    private static bool TryParseVersion(string? etag, out string version)
    {
        version = string.Empty;
        if (etag is not { Length: 14 } || etag[0] != '"' || etag[^1] != '"') return false;
        var candidate = etag[1..^1];
        Span<byte> bytes = stackalloc byte[8];
        if (!Convert.TryFromBase64String(candidate, bytes, out var count) || count != bytes.Length ||
            Convert.ToBase64String(bytes) != candidate) return false;
        version = candidate;
        return true;
    }
}
