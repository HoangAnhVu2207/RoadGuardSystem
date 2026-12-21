namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;

public sealed record SourceDecisionView(string Status, string SourceKind, Guid SourceId, Guid? DecisionId = null,
    string? Decision = null, Guid? DefectId = null, string? Reason = null, Guid? ActorId = null,
    DateTimeOffset? DecidedAt = null, string? Version = null);
public sealed record SourceGps(string Source, double? Latitude, double? Longitude, double? AccuracyMeters = null);
public sealed record SourceEvidence(string Kind, Guid? FileId, Guid? EvidenceId, string? ContentPath,
    DateTimeOffset? CapturedAt = null, SourceGps? Gps = null, Guid? SupplementId = null,
    Guid? TaskId = null, Guid? SubmissionId = null, long? TimestampMs = null,
    decimal[]? BoundingBox = null, int? FrameWidth = null, int? FrameHeight = null);
public sealed record SourceSupplement(Guid Id, string? Description, DateTimeOffset ReceivedAt);
public sealed record DefectSourceItem(string SourceKind, Guid SourceId, Guid? CaseId = null, Guid? ReportId = null,
    Guid? DetectionId = null, string? Description = null, DateTimeOffset? ReceivedAt = null,
    DateTimeOffset? DetectedAt = null, SourceEvidence[]? Evidence = null, SourceSupplement[]? Supplements = null,
    string? EvidenceStatus = null, Guid? JobId = null, string? Mode = null);
public sealed record DefectLocation(string Status, int? Srid, string? Wkt, string? Authority,
    string? AxisOrder, string? Unit, string? ProfilePath, SourceGps? Gps);
public sealed record DefectSourcePage(Guid DefectId, DefectLocation Location, DefectSourceItem[] Items,
    SourceEvidence[] MeasurementEvidence, string? NextCursor);
