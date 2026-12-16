using System.Text.Json;
using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewResultBatchInput(
    [property: JsonRequired] Guid AssignmentId, [property: JsonRequired] Guid DeviceId,
    [property: JsonRequired] Guid SnapshotId, [property: JsonRequired] Guid RevisionId,
    [property: JsonRequired] Guid TimeAnchorId, [property: JsonRequired] Guid BatchId,
    [property: JsonRequired] JsonElement[] Entries);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewResultEntryInput([property: JsonRequired] Guid ClientResultId, [property: JsonRequired] string Kind,
    [property: JsonRequired] CrewResultPhotoInput[] Before, CrewResultPhotoInput[]? After, Guid? DefectId, Guid? LocalDefectId,
    string? Code, CrewResultCaptureInput? Point, ProjectFastTrackMeasurements? Measurements, Guid? VerificationTargetId,
    string? Outcome, string? Note, int? Round, DateTimeOffset? PerformedAt, DateTimeOffset? FinishedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewResultPhotoInput([property: JsonRequired] Guid FileId, [property: JsonRequired] Guid CaptureOriginId,
    CrewResultCaptureInput? Capture, DateTimeOffset? CapturedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewResultCaptureInput(
    [property: JsonRequired] double Latitude, [property: JsonRequired] double Longitude,
    [property: JsonRequired] double AccuracyMeters, [property: JsonRequired] DateTimeOffset CapturedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskCompleteInput([property: JsonRequired] Guid AssignmentId, [property: JsonRequired] Guid[] ResultIds,
    [property: JsonRequired] bool ZeroFindings, string? LateReason, DateTimeOffset? FinishedAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskSubmitNormalInput([property: JsonRequired] Guid AssignmentId, [property: JsonRequired] int Round,
    [property: JsonRequired] Guid[] ResultIds, string? LateReason, DateTimeOffset? FinishedAt);

public sealed record CrewTaskProgressQuery(Guid? AssignmentId, int? Round, Guid? BatchId);
public sealed record CrewResultTiming(DateTimeOffset DueAt, DateTimeOffset? FinishedAt, DateTimeOffset ReceivedAt,
    bool? WorkLate, bool SyncLate, string? LateReason = null);
public sealed record CrewMeasurementRule(string Code, string[] RequiredFields, IReadOnlyDictionary<string, string> Units, int RuleVersion);
public sealed record CrewResultIssue(string Section, string Field, string Reason);
public sealed record CrewResultReceipt(Guid ClientResultId, Guid? ResultId, Guid? DefectId, string Status,
    string? Code, Guid? LocalDefectId, CrewResultTiming? Timing = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CrewResultIssue[]? Issues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RecoveryAction = null);
