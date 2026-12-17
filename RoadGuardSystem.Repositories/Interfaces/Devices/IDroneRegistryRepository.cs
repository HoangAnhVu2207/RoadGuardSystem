namespace RoadGuardSystem.Repositories.Devices;

public sealed record DroneRegistryFact(Guid Id, string SerialNo, string? Model, string Status, string? ChecklistVersion, string Version);
public sealed record DroneRegistryResult(int Status, string? Code = null, DroneRegistryFact[]? Items = null, DroneRegistryFact? Item = null);
public sealed record DroneRegistryWrite(Guid? Id, string? SerialNo, string? Model, string? Status, string? ChecklistVersion, string Reason, string? ExpectedVersion, string Key, bool ModelSpecified, bool StatusSpecified, bool ChecklistVersionSpecified);
public interface IDroneRegistryRepository
{
    Task<DroneRegistryResult> ReadAsync(Guid actor, Guid? id, string? status, Guid? afterId, int take, CancellationToken token, string? sort = null, string? search = null);
    Task<DroneRegistryResult> WriteAsync(Guid actor, DroneRegistryWrite command, Guid? correlationId, CancellationToken token);
}
