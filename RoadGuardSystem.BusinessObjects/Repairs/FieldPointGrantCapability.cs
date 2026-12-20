namespace RoadGuardSystem.BusinessObjects.Repairs;

// Explicit permission for newly discovered points, separate from the parent's target repair/measurement mode.
// Existing grants are never silently upgraded. Revocation/expiry still comes from the referenced immutable grant.
public sealed record FieldPointGrantCapability(Guid GrantId, Guid ProjectId, Guid TaskId, Guid AssignmentId,
    Guid CrewId, Guid IssuedBy, DateTimeOffset IssuedAt);
