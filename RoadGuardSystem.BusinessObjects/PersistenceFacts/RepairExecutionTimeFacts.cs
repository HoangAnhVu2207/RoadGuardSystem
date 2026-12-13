using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;

// Read-only diagnostics. Neither signature admission nor file verification establishes original time.
public sealed record RepairExecutionEventTimeFact(Guid EffectId, Guid OriginId, Guid OriginalActorId,
    string ContentHash, DateTimeOffset ClaimedAt, DateTimeOffset ServerReceivedAt,
    DateTimeOffset? VerifiedOriginalAt, string TimeProvenance,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] OfflineTimeAssessment? TimeAssessment = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] RepairExecutionSyncFact? Sync = null);

public sealed record RepairExecutionSyncFact(string State, bool DurableAcknowledgment);

// Time-only preflight, never a substitute for eligibility, evidence or current review authority.
public sealed record FastTrackExecutionTimeFact(string SupportedWorkflow, string TimeReadiness,
    Guid? AuthorizationId, DateTimeOffset? OriginalVerifiedStart, DateTimeOffset? ExecutionExpiresAt,
    string WindowState, DateTimeOffset ServerNow,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackOfflineReviewAvailabilityFact? OfflineReview = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackTimeReconciliation? TimeReconciliation = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackOfflineReviewAvailabilityFact? ReconciledReview = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackOfflineAuthorityReviewFact? OfflineAuthority = null);

public sealed record RepairAttemptTimeSnapshotFact(Guid AttemptId, Guid EffectiveSubmissionId,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, string TimeProvenance);

public sealed record RepairExecutionTimeFact(Guid BindingId, Guid TaskId, Guid AssignmentId,
    RepairExecutionEventTimeFact? Start, RepairExecutionEventTimeFact? Finish,
    RepairAttemptTimeSnapshotFact? Attempt, string[] MissingReasons, string ReconciliationAvailability,
    Guid? SyncClockId, DateTimeOffset? OriginalSyncDueAt,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] NormalOfflineReviewAvailabilityFact? NormalOfflineReview = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackExecutionTimeFact? FastTrack = null);
