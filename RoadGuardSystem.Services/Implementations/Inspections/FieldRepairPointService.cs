using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Inspections;

namespace RoadGuardSystem.Services.Implementations.Inspections;

public sealed partial class FieldRepairPointService(IFieldRepairPointRepository repository, IProjectScopeGuard scope,
    IRoutingCursorCodec cursors, IFieldPolicyPointRepository? policy = null) : IFieldRepairPointService
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private sealed record Cursor(int Schema, Guid Actor, UserRoleCode Role, Guid Project,
        Guid? ParentTask, string? State, int Limit, Guid AfterId);

    public async Task<RepairWorkflowResult> CorrectSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointSourceCorrectionInput input, string? key, string? pointEtag, CancellationToken token)
    {
        if (input is null || actor == Guid.Empty || project == Guid.Empty || point == Guid.Empty || input.OriginId == Guid.Empty)
            return new(400, "validation_error");
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(pointEtag)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ',') || !TryVersion(pointEtag, out var version) ||
            !TryVersion("\"" + input.SourceVersion + "\"", out _)) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        var result = await repository.CorrectPointSourceAsync(actor, role, project, point, input, key, version, token);
        return result.Status < 400 && result.Value is JsonElement json
            ? result with { Value = json.Deserialize<FieldDiscoveryView>(Json) } : result;
    }

    public Task<RepairWorkflowResult> HistoryAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        Guid? afterEntryId, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || pointId == Guid.Empty || afterEntryId == Guid.Empty)
            return Task.FromResult(new RepairWorkflowResult(400, "validation_error"));
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew))
            return Task.FromResult(new RepairWorkflowResult(403, "access_forbidden"));
        return HistoryCoreAsync(actor, role, project, pointId, afterEntryId, token);
    }

    public async Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || task == Guid.Empty) return new(400, "validation_error");
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return await repository.ListPointGrantsAsync(actor, role, project, task, token);
    }

    public async Task<RepairWorkflowResult> GrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string? key, string? parentEtag, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || task == Guid.Empty || input is null) return new(400, "validation_error");
        if (role != UserRoleCode.ProjectManager) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(parentEtag)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ',') || !TryVersion(parentEtag, out var version)) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        return await repository.CreatePointGrantAsync(actor, role, project, task, input, key, version, token);
    }

    public async Task<RepairWorkflowResult> ExecuteAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldPointCommand command, string? key, string? etag, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || point == Guid.Empty || command.OriginId == Guid.Empty)
            return new(400, "validation_error");
        if (role != (command.Action is "review" or "confirm" or "dispose" or "stop" or "measurement-review" ? UserRoleCode.ProjectManager : UserRoleCode.RepairCrew))
            return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(etag)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ',') || !TryVersion(etag, out var version))
            return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        if (policy is not null && await policy.IsPolicyPointAsync(project, point, token))
        {
            if (command.Action == "assess" && command.Input is not FieldPolicyPointAssessmentInput)
                return new(400, "policy_facts_required");
            return await policy.ExecutePolicyPointAsync(actor, role, project, point, command, key, version, token);
        }
        if (command.Action is "normal-referral" or "measurement-review" ||
            command.Input is FieldPolicyPointAssessmentInput or FieldPointAssessmentRequest) return new(409, "policy_point_required");
        var result = await repository.ExecutePointAsync(actor, role, project, point, command, key, version, token);
        return result.Status < 400 && result.Value is JsonElement json
            ? result with { Value = json.Deserialize<FieldPointActionView>(Json) ?? throw new InvalidOperationException("Missing committed point result.") }
            : result;
    }

    public async Task<RepairWorkflowResult> SubmitSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string? key, string? sourceEtag, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || point == Guid.Empty || input is null)
            return new(400, "validation_error");
        if (role != UserRoleCode.RepairCrew) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(sourceEtag)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ',') || !TryVersion(sourceEtag, out var version))
            return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        if (policy is not null && await policy.IsPolicyPointAsync(project, point, token))
            return await policy.SubmitPolicyPointSourceAsync(actor, role, project, point, input, key, version, token);
        var result = await repository.SubmitPointSourceAsync(actor, role, project, point, input, key, version, token);
        if (result.Status >= 400) return result;
        return result.Value is JsonElement json
            ? result with { Value = json.Deserialize<FieldDiscoveryView>(Json) ?? throw new InvalidOperationException("Committed source receipt is missing.") }
            : result;
    }

    public async Task<RepairWorkflowResult> RecordAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldRepairPointCreateDto input, string? key, string? parentEtag, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || task == Guid.Empty || input is null ||
            input.ClientObservationId == Guid.Empty || input.AssignmentId == Guid.Empty) return new(400, "validation_error");
        if (role != UserRoleCode.RepairCrew) return new(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(parentEtag)) return new(428, "precondition_required");
        if (key.Length > 150 || key.Any(c => c is < '!' or > '~' or ',')) return new(400, "validation_error");
        if (!TryVersion(parentEtag, out var version)) return new(400, "validation_error");
        if (await scope.AuthorizeAsync(actor, role, project, token) is null) return new(403, "access_forbidden");
        if (input.FlowVersion is not null || input.SubjectKind is not null)
        {
            if (input.FlowVersion != 3 || input.SubjectKind is not ("ASSIGNED_DEFECT" or "DISCOVERED_SOURCE") || policy is null)
                return new(400, "validation_error");
            return await policy.RecordPolicyPointAsync(actor, role, project, task,
                new(input.ClientObservationId, input.AssignmentId, input.SubjectKind), key, version, token);
        }
        var result = await repository.RecordPointAsync(actor, role, project, task,
            new(input.ClientObservationId, input.AssignmentId), key, version, token);
        if (result.Status >= 400) return result;
        var view = result.Value is JsonElement json ? json.Deserialize<FieldRepairPointView>(Json) : result.Value as FieldRepairPointView;
        if (view is null) throw new InvalidOperationException("The committed point receipt has no typed view.");
        return result with { Value = Map(view) };
    }

    public async Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTaskId, string? state, int limit, string? cursor, CancellationToken token)
    {
        if (actor == Guid.Empty || project == Guid.Empty || point == Guid.Empty || parentTaskId == Guid.Empty || limit is < 1 or > 100 ||
            cursor is { Length: 0 or > 4096 })
            return new(400, "validation_error");
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        Guid? after = null;
        if (cursor is not null)
        {
            Cursor? decoded;
            try { decoded = JsonSerializer.Deserialize<Cursor>(cursors.Unprotect(cursor), Json); }
            catch (Exception e) when (e is CryptographicException or FormatException or JsonException) { return new(400, "validation_error"); }
            if (decoded is null || decoded.Schema != 2 || decoded.Actor != actor || decoded.Role != role ||
                decoded.Project != project || decoded.ParentTask != parentTaskId || decoded.State != state ||
                decoded.Limit != limit || decoded.AfterId == Guid.Empty || point is not null) return new(400, "validation_error");
            after = decoded.AfterId;
        }
        if (point is Guid policyId && policy is not null && await policy.IsPolicyPointAsync(project, policyId, token))
            return await policy.ReadPolicyPointAsync(actor, role, project, point, parentTaskId, state, limit, after, token);
        var result = await repository.ReadPointAsync(actor, role, project, point, parentTaskId, state, limit, after,
            async ct => await scope.AuthorizeAsync(actor, role, project, ct) is not null, token);
        if (result.Status >= 400) return result;
        if (result.Value is FieldRepairPointView detail) return result with { Value = Map(detail) };
        if (result.Value is not FieldRepairPointPage page) throw new InvalidOperationException("Point query has no typed page.");
        var next = page.NextAfterId is Guid last ? cursors.Protect(JsonSerializer.Serialize(new Cursor(2, actor, role,
            project, parentTaskId, state, limit, last), Json)) : null;
        return result with
        {
            Value = new FieldRepairPointPageDto(page.Items.Select(x => new FieldRepairPointListItemDto(
            x.Id, x.ParentTaskId, x.CrewId, x.State, x.SourceState, x.CreatedAt, x.Version)).ToArray(), next, limit)
        };
    }

    private static bool TryVersion(string etag, out string version)
    {
        version = "";
        if (etag.Length != 14 || etag[0] != '"' || etag[^1] != '"') return false;
        Span<byte> bytes = stackalloc byte[8];
        if (!Convert.TryFromBase64String(etag[1..^1], bytes, out var count) || count != 8 ||
            Convert.ToBase64String(bytes) != etag[1..^1]) return false;
        version = etag[1..^1]; return true;
    }
    private static FieldRepairPointViewDto Map(FieldRepairPointView x) => new(x.Id, x.ProjectId, x.ParentTaskId,
        x.AssignmentId, x.CrewId, x.FlowVersion, x.State, x.SourceState, x.DefectId, x.Version, x.CreatedAt,
        x.LatestAssessmentId, x.LatestSubmissionId, x.StartedAt, x.FinishedAt, x.WindowExpiresAt, x.ConfirmedAt, x.SourceVersion, x.ExecutionTimeBasis, x.ClaimedStartedAt, x.ClaimedFinishedAt);
}
