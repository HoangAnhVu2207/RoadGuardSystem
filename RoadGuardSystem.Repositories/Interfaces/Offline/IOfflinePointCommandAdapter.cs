using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Offline;

public sealed record OfflinePointSnapshotQuery(Guid ProjectId, Guid TaskId, Guid AssignmentId, Guid ActorId,
    Guid DeviceRegistrationId, Guid SnapshotId, DateTimeOffset IssuedAt, int ProtocolVersion = 3);
public sealed record OfflinePointCoreCommand(OfflineOperationData Operation, Guid ProjectId, Guid CallerId,
    UserRoleCode CallerRole, OfflineFieldAdmissionFacts Admission, string ExpectedVersion);
public sealed record OfflinePointEffect(int Status, string? Code, Guid? EffectId, Guid? CanonicalOriginId,
    string? ResourceVersion, object? SafeOutcome);

// Shares the actual point writer and caller transaction. No separate point policy engine or client proof flags.
public interface IOfflinePointCommandAdapter
{
    Task<object> ReadAuthorityInTransactionAsync(OfflinePointSnapshotQuery query, CancellationToken token);
    Task<OfflinePointEffect> ApplyInTransactionAsync(OfflinePointCoreCommand command, CancellationToken token);
}

public interface IOfflinePointAdmissionValidator
{
    Task GuardDurablePointEffectAsync(Guid projectId, Guid bindingId, CancellationToken token);
    Task<OfflineFieldAdmissionFacts> ValidatePointAsync(OfflineOperationData operation, Guid projectId,
        RoadGuardSystem.Repositories.Inspections.FieldAdmissionContext admission, CancellationToken token);
}
