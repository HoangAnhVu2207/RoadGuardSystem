using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class SurveyV2PersistenceService
{
    private async Task<bool> GpsSupplementConflictAsync(SurveyRequest task, Guid surveyId,
        DatasetScopeItem[] requested, DateTimeOffset? dueAt, DateTimeOffset now, CancellationToken token)
    {
        var dataset = await _context.SurveyDataVersions.AsNoTracking()
            .Where(x => x.SurveyId == surveyId && x.Status == SurveyDataVersionStatus.ServerConfirmed)
            .OrderByDescending(x => x.ConfirmedAt).ThenByDescending(x => x.Id)
            .Select(x => new { x.Id, x.ScopeManifest }).FirstOrDefaultAsync(token);
        if (dataset is null || !(await SurveyVideoGpsChecks.ReadAsync(_context, dataset.Id, token))
                .Values.Any(x => x.Status == "SUPPLEMENT_REQUIRED"))
            return false;

        var submitted = JsonSerializer.Deserialize<DatasetScopeItem[]>(dataset.ScopeManifest ?? "[]", DatasetScopeJsonOptions) ?? [];
        ValidateCompletionScope(submitted);
        await CheckSupplementLengthAsync(task.Id, submitted, token);
        var scope = ScopeKeys(requested);
        if (!scope.SetEquals(ScopeKeys(submitted))) return true;

        var children = await _context.SurveyRequests.AsNoTracking()
            .Where(x => x.ParentTaskId == task.Id && x.ProjectId == task.ProjectId &&
                x.Status != SurveyRequestStatus.Cancelled && x.Status != SurveyRequestStatus.Rejected)
            .ToArrayAsync(token);
        foreach (var child in children)
        {
            if (scope.SetEquals(await TaskPlanScopeAsync(child, token))) return true;
        }

        if ((dueAt ?? task.DueAt) <= now)
            throw new SurveyScheduleException(new("survey_supplement_due_at_required", "dueAt"));
        return false;
    }
    private async Task CheckSupplementLengthAsync(Guid taskId, DatasetScopeItem[] scope, CancellationToken token)
    {
        var selection = scope.Select(item => new SurveyScopeSelection(
            item.RouteVersionId, item.SegmentSetId, item.SegmentIds, item.TargetBand)).ToArray();
        SurveyScopePolicy.CheckLength(await _scopePolicy.ReadRangesAsync(selection, token), selection, taskId: taskId);
    }
}
