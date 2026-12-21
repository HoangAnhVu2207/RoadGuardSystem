using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class DefectGroupRepository
{
    private async Task<DefectGroupResultFact> ReadAsync(DefectGroupCommand c, CancellationToken token)
    {
        var query = c.Input as DefectGroupListInputFact ?? new(null, 50);
        if (query.Limit is < 1 or > 100 || query.AfterId == Guid.Empty || query.GroupId == Guid.Empty) Deny(400, "validation_error");
        if (c.Action == "list")
        {
            var rows = db.Set<DefectGroup>().AsNoTracking().Where(x => x.ProjectId == c.ProjectId);
            if (query.AfterId is Guid after) rows = rows.Where(x => x.Id.CompareTo(after) > 0);
            var page = await rows.OrderBy(x => x.Id).Take(query.Limit + 1).ToArrayAsync(token);
            var items = new List<object>();
            foreach (var group in page.Take(query.Limit)) items.Add(await GroupViewAsync(group, token));
            return new(200, Value: new { items, nextCursor = page.Length > query.Limit ? page[query.Limit - 1].Id : (Guid?)null });
        }
        if (c.Action == "get")
        {
            var group = await GroupAsync(c.ProjectId, c.GroupId!.Value, token);
            return new(200, Value: await GroupViewAsync(group, token), Version: Version(group));
        }
        if (c.Action == "batches")
        {
            var rows = db.Set<MeasurementBatch>().AsNoTracking().Where(x => x.ProjectId == c.ProjectId);
            if (query.GroupId is Guid group) rows = rows.Where(x => x.GroupId == group);
            if (c.Role == UserRoleCode.RepairCrew) rows = rows.Where(x => db.Set<MeasurementBatchItem>().Any(i => i.BatchId == x.Id &&
                db.FieldInspectionAssignments.Any(a => a.FieldInspectionTaskId == i.FieldTaskId && a.AssignedToUserId == c.ActorId &&
                    a.Status == FieldInspectionAssignmentStatus.Active && a.EndedAt == null)));
            if (query.AfterId is Guid after) rows = rows.Where(x => x.Id.CompareTo(after) > 0);
            var page = await rows.OrderBy(x => x.Id).Take(query.Limit + 1).ToArrayAsync(token);
            var items = new List<object>();
            foreach (var batch in page.Take(query.Limit)) items.Add(await BatchViewAsync(c, batch, token));
            return new(200, Value: new { items, nextCursor = page.Length > query.Limit ? page[query.Limit - 1].Id : (Guid?)null });
        }
        if (c.Action is "batch" or "batch-history")
        {
            var batch = await db.Set<MeasurementBatch>().AsNoTracking().SingleOrDefaultAsync(x => x.ProjectId == c.ProjectId && x.Id == c.ResourceId, token);
            if (batch is null) Deny(404, "not_found");
            if (c.Action == "batch") return new(200, Value: await BatchViewAsync(c, batch, token), Version: Convert.ToBase64String(batch.RowVersion));
        }
        var history = db.Set<DefectGroupHistory>().AsNoTracking().Where(x => db.Set<DefectGroup>().Any(g =>
            g.Id == x.GroupId && g.ProjectId == c.ProjectId));
        history = c.Action == "batch-history" ? history.Where(x => x.BatchId == c.ResourceId) : history.Where(x => x.GroupId == c.GroupId);
        if (query.AfterId is Guid afterHistory) history = history.Where(x => x.Id.CompareTo(afterHistory) > 0);
        var events = await history.OrderBy(x => x.Id).Take(query.Limit + 1).ToArrayAsync(token);
        return new(200, Value: new
        {
            items = events.Take(query.Limit).Select(x => new
            {
                x.Id,
                x.GroupId,
                x.BatchId,
                x.ActorId,
                x.Action,
                x.OccurredAt,
                facts = JsonSerializer.Deserialize<JsonElement>(x.PayloadJson)
            }),
            nextCursor = events.Length > query.Limit ? events[query.Limit - 1].Id : (Guid?)null
        });
    }
    private async Task<object> GroupViewAsync(DefectGroup model, CancellationToken token)
    {
        var members = await (from member in db.Set<DefectGroupMember>().AsNoTracking()
                             join defect in db.Defects.AsNoTracking() on member.DefectId equals defect.Id
                             where member.GroupId == model.Id && defect.ProjectId == model.ProjectId
                             orderby member.AddedAt, member.Id
                             select new
                             {
                                 member.Id,
                                 member.DefectId,
                                 member.DefectVersionAtAdd,
                                 member.AddedAt,
                                 member.RemovedAt,
                                 member.RemovalReason,
                                 defectStatus = defect.Status,
                                 currentDefectVersion = EF.Property<byte[]>(defect, "RowVersion")
                             }).ToArrayAsync(token);
        var batches = await db.Set<MeasurementBatch>().AsNoTracking().Where(x => x.GroupId == model.Id)
            .OrderBy(x => x.Id).Select(x => x.Id).ToArrayAsync(token);
        var defectIds = members.Select(x => x.DefectId).Distinct().ToArray();
        var repairLinks = await db.RepairPackages.AsNoTracking()
            .Where(p => p.ProjectId == model.ProjectId && defectIds.Contains(p.DefectId))
            .SelectMany(p => p.Items.Select(i => new
            {
                packageId = p.Id,
                itemId = i.Id,
                i.DefectId,
                mode = i.Mode,
                state = i.State,
                path = "/api/v1/projects/" + model.ProjectId + "/repair-packages/" + p.Id + "/items/" + i.Id
            }))
            .ToArrayAsync(token);
        var dispatchLinks = await db.Set<NormalDispatchGroupMember>().AsNoTracking()
            .Where(x => x.ProjectId == model.ProjectId && defectIds.Contains(x.DefectId))
            .Select(x => new { x.GroupId, x.PackageId, x.ItemId, x.DefectId, x.ActiveReservation }).ToArrayAsync(token);
        var caseLinks = await (from source in db.Set<HuyDefectSourceLink>().AsNoTracking()
                               join report in db.Set<HuyCaseReportLink>().AsNoTracking() on source.ReportSourceId equals (Guid?)report.ReportId
                               join incident in db.Set<IncidentCase>().AsNoTracking() on report.CaseId equals incident.Id
                               where source.ProjectId == model.ProjectId && incident.ProjectId == model.ProjectId &&
                                   defectIds.Contains(source.DefectId) && source.EndedAt == null && report.EndedAt == null
                               select new { source.DefectId, report.CaseId, report.ReportId }).Distinct().ToArrayAsync(token);
        var caseIds = caseLinks.Select(x => x.CaseId).Distinct().ToArray();
        var publicationLinks = await (from link in db.Set<HuyPublicationDefect>().AsNoTracking()
                                      join publication in db.Set<CasePublication>().AsNoTracking() on link.PublicationId equals publication.Id
                                      where defectIds.Contains(link.DefectId) && caseIds.Contains(publication.CaseId)
                                      select new { link.DefectId, link.PublicationId, publication.CaseId }).ToArrayAsync(token);
        return new
        {
            model.Id,
            model.ProjectId,
            model.DisplayName,
            status = model.Status.ToString().ToUpperInvariant(),
            model.CreatedAt,
            model.ClosedAt,
            version = Version(model),
            members,
            batchIds = batches,
            workflowLinks = new { repairLinks, dispatchLinks, caseLinks, publicationLinks }
        };
    }
    private async Task<object> BatchViewAsync(DefectGroupCommand c, MeasurementBatch batch, CancellationToken token)
    {
        var items = db.Set<MeasurementBatchItem>().AsNoTracking().Where(x => x.BatchId == batch.Id);
        if (c.Role == UserRoleCode.RepairCrew)
            items = items.Where(i => db.FieldInspectionAssignments.Any(a => a.FieldInspectionTaskId == i.FieldTaskId &&
                a.AssignedToUserId == c.ActorId && a.Status == FieldInspectionAssignmentStatus.Active && a.EndedAt == null));
        var rows = await (from item in items
                          join task in db.FieldInspectionTasks.AsNoTracking() on item.FieldTaskId equals task.Id
                          where task.ProjectId == c.ProjectId && task.DefectId == item.DefectId
                          orderby item.Id
                          select new
                          {
                              item.Id,
                              item.DefectId,
                              item.FieldTaskId,
                              item.DefectVersionAtDispatch,
                              task.Status,
                              task.RequiredMeasurementType,
                              task.MeasurementScope,
                              task.Instructions,
                              task.RowVersion,
                              task.Purpose,
                              task.SourceKind,
                              task.FieldDiscoveryId,
                              submitted = db.Set<FieldInspectionSubmission>().Any(s => s.TaskId == task.Id && s.ProjectId == c.ProjectId),
                              pmReviewed = db.Set<FieldInspectionReview>().Any(r => r.TaskId == task.Id && r.ProjectId == c.ProjectId),
                              assignedToUserId = db.FieldInspectionAssignments.Where(a => a.FieldInspectionTaskId == task.Id &&
                                  a.Status == FieldInspectionAssignmentStatus.Active && a.EndedAt == null).Select(a => (Guid?)a.AssignedToUserId).SingleOrDefault()
                          }).ToArrayAsync(token);
        if (c.Role == UserRoleCode.RepairCrew && rows.Length == 0) Deny(403, "access_forbidden");
        var taskIds = rows.Select(x => x.FieldTaskId).ToArray();
        var intents = await db.Set<FieldPolicyTaskIntent>().AsNoTracking().Where(x => x.ProjectId == c.ProjectId &&
            taskIds.Contains(x.TaskId)).ToDictionaryAsync(x => x.TaskId, token);
        return new
        {
            batch.Id,
            batch.ProjectId,
            batch.GroupId,
            batch.ParentBatchId,
            batch.AssignedCrewId,
            batch.DueAt,
            batch.Instructions,
            batch.CreatedAt,
            version = Convert.ToBase64String(batch.RowVersion),
            progressScope = c.Role == UserRoleCode.RepairCrew ? "VISIBLE_TASKS" : "ENTIRE_BATCH",
            progress = new
            {
                assignedCount = rows.Length,
                submittedCount = rows.Count(x => x.submitted),
                pmReviewedCount = rows.Count(x => x.pmReviewed),
                pmConfirmedCount = rows.Count(x => x.Status == FieldInspectionTaskStatus.Completed),
                reworkCount = rows.Count(x => x.Status == FieldInspectionTaskStatus.SupplementRequired),
                completedCount = rows.Count(x => x.Status == FieldInspectionTaskStatus.Completed),
                cancelledCount = rows.Count(x => x.Status == FieldInspectionTaskStatus.Cancelled)
            },
            items = rows.Select(x => new
            {
                x.Id,
                x.DefectId,
                x.FieldTaskId,
                x.DefectVersionAtDispatch,
                status = x.Status.ToString(),
                x.RequiredMeasurementType,
                x.MeasurementScope,
                x.Instructions,
                version = Convert.ToBase64String(x.RowVersion),
                purpose = x.Purpose.ToString(),
                x.SourceKind,
                x.FieldDiscoveryId,
                x.assignedToUserId,
                measurementExecutionMode = intents.GetValueOrDefault(x.FieldTaskId)?.Mode,
                policySetRevisionId = intents.GetValueOrDefault(x.FieldTaskId)?.PolicySetId,
                fieldTaskPath = $"/api/v1/projects/{batch.ProjectId}/field-inspection-tasks/{x.FieldTaskId}",
                defectPath = $"/api/v1/projects/{batch.ProjectId}/defects/{x.DefectId}"
            })
        };
    }
}
