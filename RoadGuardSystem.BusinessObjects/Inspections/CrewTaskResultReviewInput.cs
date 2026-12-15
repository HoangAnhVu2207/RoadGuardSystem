using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskResultReviewInput(
    [property: JsonRequired] string Decision, [property: JsonRequired] string Reason, string? Severity);
