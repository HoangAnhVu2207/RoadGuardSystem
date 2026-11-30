using RoadGuardSystem.BusinessObjects.Offline;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;

// Read-only diagnostics. Neither signature admission nor file verification establishes original time.
public sealed record RepairExecutionEventTimeFact(Guid EffectId, Guid OriginId, Guid OriginalActorId,
    string ContentHash, DateTimeOffset ClaimedAt, DateTimeOffset ServerReceivedAt,
    DateTimeOffset? VerifiedOriginalAt, string TimeProvenance,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineTimeAssessment? TimeAssessment = null);

public sealed record RepairAttemptTimeSnapshotFact(Guid AttemptId, Guid EffectiveSubmissionId,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string TimeProvenance);

public sealed record RepairExecutionTimeFact(Guid BindingId, Guid TaskId, Guid AssignmentId,
    RepairExecutionEventTimeFact? Start, RepairExecutionEventTimeFact? Finish,
    RepairAttemptTimeSnapshotFact? Attempt, string[] MissingReasons, string ReconciliationAvailability,
    Guid? SyncClockId, DateTimeOffset? OriginalSyncDueAt,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] NormalOfflineReviewAvailabilityFact? NormalOfflineReview = null);
