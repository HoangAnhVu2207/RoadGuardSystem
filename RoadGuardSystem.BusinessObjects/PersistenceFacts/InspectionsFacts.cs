using System.Text.Json.Serialization;
namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;

// Materialized persistence commands and snapshots, independent of public transport contracts.
public sealed record FieldEvidenceDeclarationFact(Guid CaptureOriginId, Guid? FileId, string Purpose,
    string ChecksumSha256, string MediaType, DateTimeOffset? CapturedAt, string? AttemptChecklist,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? SizeBytes = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldCaptureCoordinatesFact? Coordinates = null);

// Device-declared WGS84 metadata, never independent location verification.
public sealed record FieldCaptureCoordinatesFact(double? Longitude, double? Latitude,
    double? AccuracyMeters = null, string? Source = null, DateTimeOffset? AcquiredAt = null);

public sealed record FieldEvidenceReferenceFact(Guid EvidenceLinkId, Guid CaptureOriginId, Guid? FileId,
    string? FileVersion, string ChecksumSha256, Guid OriginalActorId, Guid? SourceDeviceId,
    Guid? ActualUploaderId, Guid? OfflineAdmissionId, Guid? GrantId);

public sealed record FieldEvidenceReuseInputFact(Guid FileId, Guid SourceEvidenceId, string SourceKind, string ExpectedChecksum, string Reason);

public sealed record FieldHandoverInputFact(string PerformedPortionState, string Summary, Guid StartOriginId, Guid[] SubmissionIds, Guid? RecipientUserId);

public sealed record FieldLocationImpactActionInputFact(Guid ImpactId, string Action, string Reason, Guid? AssignedToUserId = null, FieldHandoverInputFact? Handover = null);

public sealed record FieldMeasurementInputFact(string SampleId, string Type, decimal? Value, string State,
    string? UnknownReason, string Dimension, string Unit, double? Longitude, double? Latitude,
    string? LocationReason, string Instrument, string Method, string? Notes = null);

public sealed record FieldPositionProofInputFact(string Kind, string? Checklist, double? Longitude, double? Latitude, string? ObservedSlabId = null, Guid? ObservedSegmentId = null, Guid? ObservedRouteVersionId = null, double? ObservedChainageMeters = null);

public sealed record FieldReviewInputFact(Guid SubmissionId, string Decision, string Reason);

public sealed record FieldReviewViewFact(Guid Id, Guid TaskId, Guid SubmissionId, string Decision, string ReceiptActivation);

public sealed record FieldLocationComparisonFact(string Status, string? Reason, double ThresholdMeters,
    double? DistanceMeters = null, string? Source = null, string? SampleId = null, Guid? CaptureOriginId = null,
    DateTimeOffset? CapturedAt = null, DateTimeOffset? GpsAcquiredAt = null, string? GpsSource = null,
    string? TimeBasis = null);

public sealed record FieldStartInputFact(Guid OriginId, DateTimeOffset ClaimedAt, Guid? DeviceId = null,
    long? MonotonicMilliseconds = null, string? BootId = null, string? OfflineProof = null);

public sealed record FieldVisitObservationFact(string Outcome, DateTimeOffset OccurredAt, string Detail, string? InspectedArea = null);

public sealed record FieldSubmissionInputFact(Guid OriginId, Guid StartOriginId, Guid? ParentSubmissionId,
    FieldMeasurementInputFact[]? Measurements, FieldEvidenceDeclarationFact[]? Evidence, FieldPositionProofInputFact? LocationProof,
    string CaptureType, bool? Repaired, string? UnrepairedReason, Guid? DeviceId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldVisitObservationFact? VisitObservation = null);

public sealed record FieldSubmissionViewFact(Guid Id, Guid TaskId, Guid RootId, Guid? ParentId, int Revision,
    DateTimeOffset ServerReceivedAt, DateTimeOffset OriginalReviewDueAt, string Readiness,
    string[] MissingReasons, string ContentHash, FieldMeasurementInputFact[] Measurements,
    FieldEvidenceDeclarationFact[] Evidence, string CaptureType, bool? Repaired, string? UnrepairedReason,
    FieldPositionProofInputFact? LocationProof = null, FieldEvidenceReferenceFact[]? EvidenceReferences = null, FieldSubmissionCurrentRepairFact? CurrentRepair = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldVisitObservationFact? VisitObservation = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldLocationComparisonFact? LocationComparison = null);

public sealed record FieldTaskActionInputFact(string Reason, Guid? AssignedToUserId = null, FieldHandoverInputFact? Handover = null);

public sealed record FieldTaskCreateInputFact(Guid DefectId, string DefectVersion, Guid? SurveyId, string SourceKind,
    Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId, string Purpose,
    byte RequiredMeasurementType, string MeasurementScope, string? Instructions, Guid AssignedToUserId,
    DateTimeOffset DueAt, Guid? MapPublicationId = null, Guid? CrsProfileRevisionId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? FieldDiscoveryId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? MeasurementExecutionMode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? PolicySetRevisionId = null);

public sealed record FieldTaskViewFact(Guid Id, Guid ProjectId, Guid DefectId, Guid? SurveyId, string SourceKind,
    Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId, string Purpose,
    string Mode, string Status, Guid? AssignmentId, Guid? AssignedToUserId, string Version,
    Guid? FirstStartOriginId, Guid? LatestSubmissionId, Guid? MapPublicationId, Guid? CrsProfileRevisionId,
    byte RequiredMeasurementType = 0, string? MeasurementScope = null, string? Instructions = null, DateTimeOffset? DueAt = null,
    CrewRepairContextFact? RepairContext = null, DefectTargetPointFact? DefectTarget = null, [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? TaskCode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? FieldDiscoveryId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] FieldTaskLocationReferencesFact? LocationReferences = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MeasurementExecutionMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? PolicySetRevisionId = null);

public sealed record DefectTargetPointFact(double Longitude, double Latitude);

public sealed record FieldTaskLocationReferencesFact(FieldTaskLocationReferenceFact[] Items, bool HasMore, string Version,
    string? UnavailableReason = null);
public sealed record FieldTaskLocationReferenceFact(string SourceKind, Guid SourceId, Guid? EvidenceId, Guid? FileId,
    string Source, string PositionMeaning, double Longitude, double Latitude, double? AccuracyMeters,
    DateTimeOffset? CapturedAt, long? TimestampMs, string? SourceVersion = null);

public sealed record CrewRepairContextFact(Guid PackageId, Guid ItemId, Guid BindingId, string Mode,
    string Status, string ItemVersion, string RepairPlan, string ChecklistVersion, CrewRepairAttemptFact? Attempt = null,
    CrewFinalDecisionFact? FinalDecision = null, CrewReviewRequestFact[]? ReviewRequests = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs.RepairExecutionTimeFact? ExecutionTime = null);

public sealed record CrewFinalDecisionFact(Guid DecisionId, string Result, DateTimeOffset At);
public sealed record CrewReviewRequestFact(Guid RequestId, Guid DecisionId, string Reason, DateTimeOffset At);

public sealed record CrewRepairAttemptFact(Guid AttemptId, Guid EffectiveSubmissionId, CrewRepairReviewFact? Review);

public sealed record CrewRepairReviewFact(Guid ReviewId, string Decision, string? Reason = null);

public sealed record FieldVerificationSourceFactsFact(Guid TaskId, Guid DefectId, Guid SubmissionId, string ContentHash,
    string Decision, Guid[] EvidenceIds, Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId);

public sealed record FieldVerificationSourceQueryFact(Guid DefectId, Guid SubmissionId, string ExpectedContentHash);

public sealed record FieldWorkflowResultFact(int Status, string? Code = null, object? Value = null, string? Version = null, bool Replayed = false);

public sealed record FieldSubmissionCurrentRepairFact(Guid ItemId, string ItemVersion, Guid? BindingId, Guid? AttemptId,
    Guid? EffectiveSubmissionId, bool IsEffectiveSubmission, Guid? ReviewId, string? ReviewDecision,
    string? ReviewReason, string ItemStatus, Guid? FinalDecisionId, string? FinalDecisionResult, string[] MissingReasons);
