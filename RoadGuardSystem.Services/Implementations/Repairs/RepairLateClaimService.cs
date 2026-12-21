using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Authorization;

namespace RoadGuardSystem.Services.Repairs;

public sealed class RepairLateClaimService(IRepairLateClaimRepository repository, IProjectScopeGuard scopeGuard) : IRepairLateClaimService
{
    public Task<RepairWorkflowResult> CreateAsync(RepairLateClaimScope scope, RepairLateClaimCreateInput input, string? key, CancellationToken ct)
        => MutateAsync(scope.ActorId, scope.Role, scope.ProjectId, UserRoleCode.RepairCrew, key, null, false,
            (accepted, _) => repository.CreateAsync(scope, input, accepted, ct), ct);
    public Task<RepairWorkflowResult> SubmitAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimSubmitInput input, string? key, string? etag, CancellationToken ct)
        => MutateAsync(scope.ActorId, scope.Role, scope.ProjectId, UserRoleCode.RepairCrew, key, etag, true,
            (accepted, version) => repository.SubmitAsync(scope, claim, input, accepted, version, ct), ct);
    public Task<RepairWorkflowResult> DecideAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimDecisionInput input, string? key, string? etag, CancellationToken ct)
        => MutateAsync(scope.ActorId, scope.Role, scope.ProjectId, UserRoleCode.ProjectManager, key, etag, true,
            (accepted, version) => repository.DecideAsync(scope, claim, input, accepted, version, ct), ct);
    public Task<RepairWorkflowResult> ReadAsync(RepairLateClaimScope scope, Guid? claim, Guid? afterId, int limit, string? state, CancellationToken ct)
        => ReadScopedAsync(scope.ActorId, scope.Role, scope.ProjectId,
            () => repository.ReadAsync(scope, claim, afterId, limit, state, ct), ct);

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
