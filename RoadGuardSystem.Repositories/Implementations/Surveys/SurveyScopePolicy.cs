using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

internal sealed class SurveyScopeRejected(SurveyScopeProblem problem) : Exception(problem.Code)
{
    public SurveyScopeProblem Problem { get; } = problem;
}

internal sealed class SurveyScopePolicy(RoadGuardDbContext db)
{
    private const int MaxLengthMeters = 3000;
    private static readonly JsonSerializerOptions ScopeJson = new(JsonSerializerDefaults.Web);

    public async Task LockRouteVersionsAsync(Guid projectId, SurveyType surveyType, Guid[] versions, CancellationToken token)
    {
        var roads = await db.RoadSectionVersions.AsNoTracking().Where(row => versions.Contains(row.Id))
            .Select(row => row.RoadSectionId).Distinct().ToArrayAsync(token);
        foreach (var roadId in roads.Order())
            await LockRoadAsync(projectId, surveyType, roadId, token);
    }

    public async Task LockRoadAsync(Guid projectId, SurveyType surveyType, Guid roadId, CancellationToken token)
    {
        var resource = $"RoadGuard.Survey:{projectId:N}:{roadId:N}:{(byte)surveyType}";
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"""DECLARE @r int; EXEC @r = sys.sp_getapplock @Resource={resource}, @LockMode=N'Exclusive', @LockOwner=N'Transaction', @LockTimeout=10000; IF @r < 0 THROW 51992, 'Survey write lock unavailable.', 1;""", token);
        }
        catch (SqlException exception) when (exception.Number == 51992)
        {
            token.ThrowIfCancellationRequested();
            throw new SurveyScopeRejected(new("survey_scope_busy"));
        }
    }

    internal sealed record SegmentRange(Guid Id, Guid SetId, Guid VersionId, Guid RoadId, double From, double To,
        double? StartStation, double? EndStation);

    public static SurveyScopeSelection[]? ReadScope(string json)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            var root = document.RootElement;
            if (root.ValueKind == JsonValueKind.Object && !root.TryGetProperty("scope", out root)) return null;
            if (root.ValueKind != JsonValueKind.Array) return null;
            var scope = root.Deserialize<SurveyScopeSelection[]>(ScopeJson);
            return scope is { Length: > 0 } && scope.All(item => item?.SegmentIds is { Length: > 0 }) ? scope : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<SegmentRange[]?> ReadRangesAsync(IReadOnlyList<SurveyScopeSelection>? scope, CancellationToken token)
    {
        if (scope is not { Count: > 0 } || scope.Any(item => item.SegmentIds is not { Length: > 0 })) return null;
        var ids = scope.SelectMany(item => item.SegmentIds).Distinct().ToArray();
        if (ids.Length == 0) return null;
        var rows = await (from segment in db.RoadSegments.AsNoTracking()
                          join version in db.RoadSectionVersions.AsNoTracking() on segment.RoadSectionVersionId equals version.Id
                          where ids.Contains(segment.Id)
                          select new
                          {
                              segment.Id,
                              segment.SegmentSetId,
                              segment.RoadSectionVersionId,
                              version.RoadSectionId,
                              segment.FromOffsetMeters,
                              segment.ToOffsetMeters,
                              segment.StartStationMeters,
                              segment.EndStationMeters
                          }).ToDictionaryAsync(row => row.Id, token);
        foreach (var item in scope)
        {
            foreach (var id in item.SegmentIds.Distinct())
            {
                if (!rows.TryGetValue(id, out var row) || row.SegmentSetId != item.SegmentSetId ||
                    row.RoadSectionVersionId != item.RouteVersionId ||
                    row.FromOffsetMeters is not double from || row.ToOffsetMeters is not double to ||
                    !double.IsFinite(from) || !double.IsFinite(to) || from < 0 || to <= from)
                    return null;
            }
        }
        return rows.Values.Select(row => new SegmentRange(row.Id, row.SegmentSetId, row.RoadSectionVersionId,
            row.RoadSectionId, row.FromOffsetMeters!.Value, row.ToOffsetMeters!.Value, row.StartStationMeters, row.EndStationMeters)).ToArray();
    }

    public static void CheckLength(SegmentRange[]? ranges, IReadOnlyList<SurveyScopeSelection> scope,
        Guid? planId = null, Guid? occurrenceId = null, Guid? taskId = null)
    {
        if (ranges is null)
            throw new SurveyScopeRejected(new("survey_source_scope_invalid", PlanId: planId, OccurrenceId: occurrenceId, TaskId: taskId, Scope: scope));
        var length = ranges.Sum(row => (decimal)row.To - (decimal)row.From);
        if (length > MaxLengthMeters)
            throw new SurveyScopeRejected(new("survey_scope_length_exceeded", SelectedLengthMeters: length,
                MaxLengthMeters: MaxLengthMeters, PlanId: planId, OccurrenceId: occurrenceId, TaskId: taskId, Scope: scope));
    }

    public async Task CheckAvailableAsync(Guid projectId, SurveyType surveyType, Guid[] roads, SegmentRange[]? requested, CancellationToken token)
    {
        var plans = await db.SurveyPlans.AsNoTracking()
            .Where(plan => plan.ProjectId == projectId && plan.SurveyType == surveyType &&
                (roads.Contains(plan.RoadSectionId) ||
                 (from scope in db.SurveyPlanScopes
                  join version in db.RoadSectionVersions on scope.RouteSectionVersionId equals version.Id
                  where scope.SurveyPlanId == plan.Id && roads.Contains(version.RoadSectionId)
                  select scope.Id).Any()) &&
                !db.SurveyPlanOccurrences.Any(occurrence => occurrence.SurveyPlanId == plan.Id && occurrence.SeriesPlanId != plan.Id) &&
                (plan.Status == SurveyPlanStatus.Planned || plan.Status == SurveyPlanStatus.Postponed || plan.Status == SurveyPlanStatus.InProgress ||
                 (plan.SurveyType == SurveyType.Periodic && plan.Status == SurveyPlanStatus.Completed &&
                  (from occurrence in db.SurveyPlanOccurrences
                   join child in db.SurveyPlans on occurrence.SurveyPlanId equals (Guid?)child.Id into children
                   from child in children.DefaultIfEmpty()
                   where occurrence.SeriesPlanId == plan.Id && (child == null ||
                       child.Status == SurveyPlanStatus.Planned || child.Status == SurveyPlanStatus.Postponed || child.Status == SurveyPlanStatus.InProgress)
                   select occurrence.Id).Any())))
            .OrderBy(plan => plan.Id)
            .ToArrayAsync(token);

        foreach (var plan in plans)
        {
            var scopes = await db.SurveyPlanScopes.AsNoTracking().Where(row => row.SurveyPlanId == plan.Id).ToArrayAsync(token);
            var selections = scopes.Length > 0
                ? ReadStoredScopes(scopes.Select(row => (row.RouteSectionVersionId, row.SegmentSetId, row.SegmentIdsJson, row.TargetBand)))
                : plan.ScopeFormatVersion == "BAND_V1" ? ReadScope(plan.OutputRequirements) : null;
            var existing = await ReadRangesAsync(selections, token);
            CheckPair(requested, existing, roads, plan.RoadSectionId,
                new("survey_scope_comparison_required", ExistingPlanId: plan.Id, ExistingPlanStatus: plan.Status switch
                {
                    SurveyPlanStatus.InProgress => "IN_PROGRESS",
                    _ => plan.Status.ToString().ToUpperInvariant()
                }));
        }

        var tasks = await db.SurveyRequests.AsNoTracking()
            .Where(task => task.ProjectId == projectId && task.SurveyType == surveyType &&
                task.SurveyPlanId == null && task.ParentTaskId == null &&
                task.Status != SurveyRequestStatus.Completed && task.Status != SurveyRequestStatus.Cancelled &&
                (task.ScopeFormatVersion == "BAND_V1" || db.SurveyAssignments.Any(assignment => assignment.SurveyRequestId == task.Id)) &&
                (roads.Contains(task.RoadSectionId) ||
                 (from scope in db.SurveyRequestScopes
                  join version in db.RoadSectionVersions on scope.RouteSectionVersionId equals version.Id
                  where scope.SurveyRequestId == task.Id && roads.Contains(version.RoadSectionId)
                  select scope.Id).Any()))
            .OrderBy(task => task.Id)
            .ToArrayAsync(token);
        foreach (var task in tasks)
        {
            var scopes = await db.SurveyRequestScopes.AsNoTracking().Where(row => row.SurveyRequestId == task.Id).ToArrayAsync(token);
            var selections = scopes.Length > 0
                ? ReadStoredScopes(scopes.Select(row => (row.RouteSectionVersionId, row.SegmentSetId, row.SegmentIdsJson, row.TargetBand)))
                : task.ScopeFormatVersion == "BAND_V1" ? ReadScope(task.OutputRequirements) : null;
            CheckPair(requested, await ReadRangesAsync(selections, token), roads, task.RoadSectionId,
                new("survey_scope_comparison_required", ExistingTaskId: task.Id));
        }
    }

    private static SurveyScopeSelection[]? ReadStoredScopes(IEnumerable<(Guid Route, Guid Set, string Segments, string Band)> rows)
    {
        try
        {
            return rows.Select(row => new SurveyScopeSelection(row.Route, row.Set,
                JsonSerializer.Deserialize<Guid[]>(row.Segments) ?? [], row.Band)).ToArray();
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static void CheckPair(SegmentRange[]? requested, SegmentRange[]? existing, Guid[] roads, Guid primaryRoad,
        SurveyScopeProblem problem)
    {
        if (requested is null || existing is null || (roads.Contains(primaryRoad) && !existing.Any(row => row.RoadId == primaryRoad)))
            throw new SurveyScopeRejected(problem);
        var intersections = new List<SurveyScopeIntersection>();
        foreach (var road in roads)
        {
            var previous = existing.Where(row => row.RoadId == road).ToArray();
            if (previous.Length == 0) continue;
            foreach (var segment in requested.Where(row => row.RoadId == road))
            {
                // Offsets from different route versions have no persisted equivalence.
                if (previous.Any(row => row.VersionId != segment.VersionId)) throw new SurveyScopeRejected(problem);
                foreach (var match in previous)
                {
                    var from = Math.Max(segment.From, match.From);
                    var to = Math.Min(segment.To, match.To);
                    if (from >= to) continue;
                    intersections.Add(new(segment.Id, match.Id, segment.VersionId, from, to,
                        segment.From >= match.From ? segment.StartStation : match.StartStation,
                        segment.To <= match.To ? segment.EndStation : match.EndStation));
                }
            }
        }
        if (intersections.Count > 0)
            throw new SurveyScopeRejected(problem with { Code = "survey_scope_overlap", Conflicts = intersections });
    }
}
