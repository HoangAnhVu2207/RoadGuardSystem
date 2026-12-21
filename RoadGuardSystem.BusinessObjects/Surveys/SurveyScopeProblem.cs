namespace RoadGuardSystem.BusinessObjects.Surveys;

public sealed record SurveyScopeSelection(Guid RouteVersionId, Guid SegmentSetId, Guid[] SegmentIds, string TargetBand);
public sealed record SurveyScopeIntersection(Guid SegmentId, Guid ExistingSegmentId, Guid RouteVersionId,
    double FromOffsetMeters, double ToOffsetMeters, double? StartStationMeters, double? EndStationMeters);

public sealed record SurveyScopeProblem(string Code, Guid? ExistingPlanId = null, Guid? ExistingTaskId = null,
    string? ExistingPlanStatus = null, IReadOnlyList<SurveyScopeIntersection>? Conflicts = null,
    decimal? SelectedLengthMeters = null, int? MaxLengthMeters = null, Guid? PlanId = null,
    Guid? OccurrenceId = null, Guid? TaskId = null, IReadOnlyList<SurveyScopeSelection>? Scope = null);
