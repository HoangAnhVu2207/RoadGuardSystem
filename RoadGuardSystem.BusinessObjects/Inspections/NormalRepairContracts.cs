using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Inspections;

public sealed record NormalPlanListQuery(int Limit, string? Cursor);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPlanSubmitInput(
    [property: JsonRequired] Guid RouteId,
    [property: JsonRequired] NormalPlanItemInput[] Items,
    [property: JsonRequired] Guid[] FastTrackResultIds,
    Guid? PreviousRevisionId = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPlanItemInput(
    [property: JsonRequired] Guid DefectId,
    [property: JsonRequired] string Method,
    [property: JsonRequired] bool Feasible,
    [property: JsonRequired] string[] CheckIds);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPlanDecisionInput(
    [property: JsonRequired] Guid PlanRevisionId,
    [property: JsonRequired] NormalPlanReviewItemInput[] Items);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPlanReviewItemInput(
    [property: JsonRequired] Guid DefectId,
    [property: JsonRequired] string Decision,
    string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalWithdrawalInput([property: JsonRequired] Guid PlanRevisionId, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalRecurrenceInput([property: JsonRequired] Guid PreviousDefectId,
    [property: JsonRequired] Guid NewDefectId, string? Reason);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPlanDispatchInput(
    [property: JsonRequired] Guid PlanRevisionId,
    [property: JsonRequired] Guid CrewId,
    [property: JsonRequired] Guid ExpectedRevisionId,
    [property: JsonRequired] DateTimeOffset EndsAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalAttemptReviewBody([property: JsonRequired] string Decision, string? Reason, DateTimeOffset? NextEndsAt);

public sealed record NormalAttemptReviewInput(Guid AttemptId, string Decision, string? Reason, DateTimeOffset? NextEndsAt);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalPackageConfirmInput([property: JsonRequired] Guid PlanRevisionId, [property: JsonRequired] int Round);
