using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskDraftInput(
    [property: JsonRequired] string Kind, [property: JsonRequired] Guid RouteId,
    [property: JsonRequired] Guid[] DefectIds, [property: JsonRequired] CrewTaskTargetInput[] VerificationTargets,
    [property: JsonRequired] DateTimeOffset EndsAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskTargetInput([property: JsonRequired] Guid PointId, Guid? CaseId, Guid? ReportId, Guid? SourceResultId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskAssignInput([property: JsonRequired] Guid CrewId, [property: JsonRequired] Guid ExpectedRevisionId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskReassignInput([property: JsonRequired] Guid NewCrewId, [property: JsonRequired] bool ContactConfirmed);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskAcceptInput([property: JsonRequired] Guid AssignmentId, [property: JsonRequired] Guid DeviceId,
    string? PreparationToken = null, CrewPreparedFile[]? PreparedFiles = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewPreparedFile(Guid FileId, string Sha256, string Receipt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskDeclineInput([property: JsonRequired] Guid AssignmentId, [property: JsonRequired] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskDeadlineInput([property: JsonRequired] DateTimeOffset EndsAt, [property: JsonRequired] string Reason);

public sealed record CrewTaskListQuery(Guid? RouteId, string? Cursor, int Limit, Guid? CrewId = null, string? Search = null);
public sealed record CrewTaskPoint(double Latitude, double Longitude, double? AccuracyMeters);
public sealed record CrewTaskDefect(Guid DefectId, string Code, CrewTaskPoint Point, Guid[] PhotoFileIds, string Severity);
public sealed record CrewTaskIssue(string Section, string Field, string Reason, Guid? DefectId = null);

public sealed record CrewTaskEvidence(Guid FileId, Guid SourceId);
public sealed record CrewTaskTarget(Guid PointId, Guid? SourceResultId, CrewTaskPoint Point, Guid? CaseId, Guid? ReportId);
