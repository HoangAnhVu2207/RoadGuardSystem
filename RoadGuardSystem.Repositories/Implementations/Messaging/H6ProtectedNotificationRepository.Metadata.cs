using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Surveys;

namespace RoadGuardSystem.Repositories.Messaging;

public sealed partial class H6ProtectedNotificationRepository
{
    // Call only with rows already admitted by Visible inside ReadAsync's transaction.
    // Fixed query groups for <=100 rows; never call ScopeAsync per inbox item.
    private async Task<Dictionary<Guid, NotificationMetadataFact>> ReadMetadataAsync(Notification[] rows, CancellationToken token)
    {
        var result = rows.ToDictionary(x => x.Id, _ => new NotificationMetadataFact());
        if (rows.Length == 0) return result;
        var ids = rows.Select(x => x.Id).ToArray();
        var scopes = await db.Set<H6NotificationScopeRow>().AsNoTracking().Where(x => ids.Contains(x.NotificationId)).ToArrayAsync(token);
        var occurrenceIds = scopes.Where(x => x.OccurrenceId.HasValue).Select(x => x.OccurrenceId!.Value).Distinct().ToArray();
        var occurrences = await db.Set<H6NotificationOccurrenceRow>().AsNoTracking().Where(x => occurrenceIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, token);
        var verified = (from row in rows
                        join scope in scopes on row.Id equals scope.NotificationId
                        where scope.OccurrenceId is Guid id && occurrences.ContainsKey(id)
                        let occurrence = occurrences[scope.OccurrenceId!.Value]
                        where scope.SourceId == row.SourceEntityId && scope.SourceKind == row.SourceEntityType &&
                            occurrence.SourceId == scope.SourceId && occurrence.SourceKind == scope.SourceKind &&
                            occurrence.ProjectId == scope.ProjectId && occurrence.EventType == scope.EventType &&
                            row.EventType == occurrence.OccurrenceKey && NotificationRegisteredTypes.Owns(occurrence.EventType)
                        select new { Row = row, Occurrence = occurrence }).ToArray();
        var fieldIds = verified.Where(x => x.Occurrence.SourceKind is "FieldTask" or "FieldInspectionTask").Select(x => x.Occurrence.SourceId).Distinct().ToArray();
        var surveyIds = verified.Where(x => x.Occurrence.SourceKind == "SurveyTask").Select(x => x.Occurrence.SourceId).Distinct().ToArray();
        var repairIds = verified.Where(x => x.Occurrence.SourceKind == "RepairWork").Select(x => x.Occurrence.SourceId).Distinct().ToArray();
        var fields = await db.FieldInspectionTasks.AsNoTracking().Where(x => fieldIds.Contains(x.Id))
            .Select(x => new { x.Id, x.ProjectId, x.TaskCode }).ToDictionaryAsync(x => x.Id, token);
        var surveys = await db.SurveyRequests.AsNoTracking().Where(x => surveyIds.Contains(x.Id))
            .Select(x => new { x.Id, x.ProjectId }).ToDictionaryAsync(x => x.Id, token);
        var repairTasks = await (from item in db.RepairItems.AsNoTracking()
                                 join binding in db.Set<RepairFieldTaskBinding>().AsNoTracking() on item.CurrentBindingId equals (Guid?)binding.Id
                                 join task in db.FieldInspectionTasks.AsNoTracking() on binding.TaskId equals task.Id
                                 where repairIds.Contains(item.Id) && binding.ItemId == item.Id && task.RepairItemId == item.Id && task.ProjectId == item.ProjectId
                                 select new { ItemId = item.Id, task.Id, task.ProjectId, task.TaskCode }).ToDictionaryAsync(x => x.ItemId, token);
        var origins = verified.Where(x => x.Occurrence.EventType == "survey.dataset.assessed.v1")
            .Select(x => x.Occurrence.OriginEventId).ToArray();
        var assessments = await (from review in db.Set<DatasetAssessment>().AsNoTracking()
                                 join dataset in db.SurveyDataVersions.AsNoTracking() on review.DatasetId equals dataset.Id
                                 join survey in db.Surveys.AsNoTracking() on dataset.SurveyId equals survey.Id
                                 where origins.Contains(review.Id)
                                 select new { review.Id, review.ReviewedAt, DatasetId = dataset.Id, survey.SurveyRequestId, survey.ProjectId }).ToDictionaryAsync(x => x.Id, token);
        foreach (var entry in verified)
        {
            var source = entry.Occurrence;
            Guid? taskId = null; Guid? taskProject = null; string? code = null; Guid? datasetId = null; Guid? assessmentId = null;
            if (source.SourceKind is "FieldTask" or "FieldInspectionTask" && fields.TryGetValue(source.SourceId, out var field) && field.ProjectId == source.ProjectId)
            { taskId = field.Id; taskProject = field.ProjectId; code = field.TaskCode; }
            else if (source.SourceKind == "SurveyTask" && surveys.TryGetValue(source.SourceId, out var survey) && survey.ProjectId == source.ProjectId)
            { taskId = survey.Id; taskProject = survey.ProjectId; }
            else if (source.SourceKind == "RepairWork" && repairTasks.TryGetValue(source.SourceId, out var repair) && repair.ProjectId == source.ProjectId)
            { taskId = repair.Id; taskProject = repair.ProjectId; code = repair.TaskCode; }
            if (source.EventType == "survey.dataset.assessed.v1" && assessments.TryGetValue(source.OriginEventId, out var assessment) &&
                assessment.ReviewedAt == source.OccurredAtUtc && assessment.SurveyRequestId == taskId && assessment.ProjectId == taskProject)
            { datasetId = assessment.DatasetId; assessmentId = assessment.Id; }
            result[entry.Row.Id] = new(source.EventType, "SYSTEM", source.ProjectId, taskId, taskProject, code, datasetId, assessmentId);
        }
        return result;
    }
}
