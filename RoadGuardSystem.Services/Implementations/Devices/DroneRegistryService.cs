using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Devices;

namespace RoadGuardSystem.Services.Implementations.Devices;

public sealed class DroneRegistryService(IDroneRegistryRepository repository)
{
    public Task<DroneRegistryResult> ReadAsync(Guid actor, UserRoleCode role, Guid? id, string? status, Guid? after, int take, CancellationToken token, string? sort = null, string? search = null)
        => role == UserRoleCode.Supervisor ? repository.ReadAsync(actor, id, status, after, take, token, sort, search) : Task.FromResult(new DroneRegistryResult(403, "access_forbidden"));

    public Task<DroneRegistryResult> WriteAsync(Guid actor, UserRoleCode role, Guid? id, string? serial, string? model,
        string? status, string? checklist, string? reason, string? key, string? etag, bool modelSpecified, bool statusSpecified, bool checklistSpecified, Guid? correlationId, CancellationToken token)
    {
        if (role != UserRoleCode.Supervisor) return Error(403, "access_forbidden");
        if (string.IsNullOrWhiteSpace(key) || id.HasValue && string.IsNullOrWhiteSpace(etag)) return Error(428, "precondition_required");
        serial = serial?.Trim(); model = Optional(model); checklist = Optional(checklist); reason = reason?.Trim();
        if ((statusSpecified && status is not ("ACTIVE" or "MAINTENANCE" or "RETIRED")) ||
            id.HasValue && !(modelSpecified || statusSpecified || checklistSpecified) || reason is not { Length: >= 1 and <= 1000 } ||
            key.Length > 150 || key.Any(c => c is < '!' or > '~') || model is { Length: > 120 } || checklist is { Length: > 50 } ||
            checklist is not null && checklist.Any(c => c is < ' ' or > '~') ||
            !id.HasValue && (serial is not { Length: >= 1 and <= 120 } || serial.Any(c => c is < ' ' or > '~')) ||
            id.HasValue && (etag is not { Length: 66 } || etag[0] != '"' || etag[^1] != '"' || etag[1..^1].Any(c => c is not (>= 'a' and <= 'f' or >= '0' and <= '9'))))
            return Error(400, "validation_error");
        return repository.WriteAsync(actor, new(id, serial, model, status, checklist, reason, id.HasValue ? etag![1..^1] : null, key, modelSpecified, statusSpecified, checklistSpecified), correlationId, token);
    }
    private static string? Optional(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();
    private static Task<DroneRegistryResult> Error(int status, string code) => Task.FromResult(new DroneRegistryResult(status, code));
}
