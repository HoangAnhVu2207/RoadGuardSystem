using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Surveys;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneMissionOffer(
    [property: JsonRequired] Guid RouteId,
    [property: JsonRequired] Guid OperatorId,
    [property: JsonRequired] string GeometryVersion,
    [property: JsonRequired] DroneLegInput[] Legs,
    [property: JsonRequired] DroneVerificationTarget[] VerificationTargets,
    [property: JsonRequired] DateTimeOffset DueAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? PlanMode = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneLegInput(
    [property: JsonRequired] Guid LegId,
    [property: JsonRequired] decimal FromM,
    [property: JsonRequired] decimal ToM,
    [property: JsonRequired] string StripId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneVerificationTarget(
    [property: JsonRequired] Guid CaseId,
    [property: JsonRequired] Guid ReportId,
    [property: JsonRequired] Guid PointId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneMissionResponse(
    [property: JsonRequired] string Decision,
    [property: JsonRequired] Guid? DroneId,
    [property: JsonRequired] string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneClipInput(
    [property: JsonRequired] Guid VideoFileId,
    [property: JsonRequired] string GeometryVersion,
    Guid? TelemetryFileId,
    Guid? ReplacesClipId);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneSupplementInput(
    [property: JsonRequired] Guid[] LegIds,
    [property: JsonRequired] string Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DroneStripConfirmationInput([property: JsonRequired] Guid[] ReviewIds);
