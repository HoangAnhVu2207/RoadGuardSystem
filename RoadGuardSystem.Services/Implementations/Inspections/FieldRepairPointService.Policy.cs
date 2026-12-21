using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed partial class FieldRepairPointService
{
    private static bool ValidKey(string key) => key.Length <= 150 && key.All(x => x is >= '!' and <= '~' and not ',');
    private async Task<RepairWorkflowResult> HistoryCoreAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        Guid? after, CancellationToken token)
    {
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        if (policy is not null && await policy.IsPolicyPointAsync(project, point, token))
            return await policy.ReadPolicyPointHistoryAsync(actor, role, project, point, after, token);
        return await repository.ReadPointHistoryAsync(actor, role, project, point, after,
            async ct => await scope.AuthorizeAsync(actor, role, project, ct) is not null, token);
    }
    public async Task<RepairWorkflowResult> PublishPolicySetAsync(Guid actor, UserRoleCode role, Guid project,
        FieldPolicySetPublishInput input, string? key, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || input is null) return new(400, "validation_error");
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key)) return new(428, "precondition_required");
        if (!ValidKey(key)) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return policy is null ? new(404, "feature_disabled") : await policy.PublishPolicySetAsync(actor, role, project, input, key, token);
    }
    public async Task<RepairWorkflowResult> ListPolicySetsAsync(Guid actor, UserRoleCode role, Guid project,
        string? state, string? search, Guid? afterId, int limit, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || afterId == Guid.Empty || limit is < 1 or > 100 ||
            search is { Length: > 200 } || state is not (null or "ACTIVE" or "SCHEDULED" or "EXPIRED" or "REVOKED"))
            return new(400, "validation_error");
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor) ||
            await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return policy is null ? new(404, "feature_disabled") :
            await policy.ListPolicySetsAsync(actor, role, project, state, search?.Trim(), afterId, limit, token);
    }
    public async Task<RepairWorkflowResult> ReadPolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid policySetId, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || policySetId == Guid.Empty) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return policy is null ? new(404, "not_found") : await policy.ReadPolicySetAsync(actor, role, project, policySetId, token);
    }
    public async Task<RepairWorkflowResult> RevokePolicySetAsync(Guid actor, UserRoleCode role, Guid project, Guid policySetId,
        FieldPolicySetRevokeInput input, string? key, string? etag, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || policySetId == Guid.Empty || input is null) return new(400, "validation_error");
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(etag)) return new(428, "precondition_required");
        if (!ValidKey(key) || !TryVersion(etag, out var version)) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return policy is null ? new(404, "not_found") : await policy.RevokePolicySetAsync(actor, role, project, policySetId, input.Reason, key, version, token);
    }
    public async Task<RepairWorkflowResult> ReadPolicyAsync(Guid actor, UserRoleCode role, Guid project, Guid? parentTaskId,
        string? state, int limit, string? cursor, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || parentTaskId == Guid.Empty || limit is < 1 or > 100 ||
            cursor is { Length: 0 or > 4096 }) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        Guid? after = null;
        if (cursor is not null)
        {
            Cursor? decoded;
            try { decoded = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(cursor), Json); }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return new(400, "validation_error"); }
            if (decoded is null || decoded.Schema != 3 || decoded.Actor != actor || decoded.Role != role ||
                decoded.Project != project || decoded.ParentTask != parentTaskId || decoded.State != state ||
                decoded.Limit != limit || decoded.AfterId == Guid.Empty) return new(400, "validation_error");
            after = decoded.AfterId;
        }
        if (policy is null) return new(404, "not_found");
        var result = await policy.ReadPolicyPointAsync(actor, role, project, null, parentTaskId, state, limit, after, token);
        if (result.Status != 200) return result;
        var page = JsonSerializer.SerializeToElement(result.Value, Json);
        var nextId = page.GetProperty("nextAfterId").ValueKind == JsonValueKind.Null ? (Guid?)null : page.GetProperty("nextAfterId").GetGuid();
        var next = nextId is Guid id ? cursors.Protect(JsonSerializer.Serialize(new Cursor(3, actor, role, project,
            parentTaskId, state, limit, id), Json)) : null;
        return result with { Value = new { items = page.GetProperty("items"), nextCursor = next, limit } };
    }
}
