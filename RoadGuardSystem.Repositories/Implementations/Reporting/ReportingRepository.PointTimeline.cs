using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reporting;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Reporting;

public sealed partial class ReportingRepository
{
    // Called in the reporting admission transaction with the role loaded from current identity, not a request parameter.
    // The old overload retains its existing metadata surface for callers without the new role-aware seam.
    public async Task<ReportingTimelineItemFact[]> OperationalTimelineAsync(Guid project, UserRoleCode role,
        ReportingFiltersFact filters, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null || role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor))
            throw new InvalidOperationException("Point timeline requires the reporting authority transaction and its current role.");
        var old = await OperationalTimelineAsync(project, filters, token);
        var points = from point in db.Set<FieldRepairPoint>().AsNoTracking()
                     join source in db.Set<FieldDiscovery>().AsNoTracking() on point.Id equals source.Id
                     where point.ProjectId == project && source.ProjectId == project && source.State != "DRAFT" &&
                         (role == UserRoleCode.ProjectManager || point.State == "CONFIRMED")
                     select point;
        var entries = await (from entry in db.Set<FieldRepairPointEntry>().AsNoTracking()
                             join point in points on entry.PointId equals point.Id
                             where entry.ProjectId == point.ProjectId && (role == UserRoleCode.ProjectManager || entry.Kind == "CONFIRMED") &&
                                 (filters.From == null || entry.RecordedAt >= filters.From) && (filters.To == null || entry.RecordedAt < filters.To)
                             select entry).ToArrayAsync(token);
        var extra = entries.Select(entry => new ReportingTimelineItemFact(entry.Id, entry.RecordedAt, null,
            "FIELD_POINT." + entry.Kind, new("FieldRepairPoint", entry.PointId, entry.ContentHash),
            "Point workflow event recorded; source and evidence require their own protected readers.", entry.ActorId)).ToList();
        if (role == UserRoleCode.ProjectManager)
        {
            var recorded = await points.Where(x => (filters.From == null || x.CreatedAt >= filters.From) &&
                (filters.To == null || x.CreatedAt < filters.To)).ToArrayAsync(token);
            extra.AddRange(recorded.Select(point => new ReportingTimelineItemFact(point.Id, point.CreatedAt, null,
                "FIELD_POINT.RECORDED", new("FieldRepairPoint", point.Id, "2"), "Point recorded under the original parent assignment.", point.CrewId)));
            var sources = await (from entry in db.Set<FieldDiscoveryEntry>().AsNoTracking()
                                 join point in points on entry.ObservationId equals point.Id
                                 where entry.ProjectId == point.ProjectId && (filters.From == null || entry.RecordedAt >= filters.From) &&
                                     (filters.To == null || entry.RecordedAt < filters.To)
                                 select entry).ToArrayAsync(token);
            extra.AddRange(sources.Select(entry => new ReportingTimelineItemFact(entry.Id, entry.RecordedAt, null,
                "FIELD_POINT_SOURCE." + entry.Kind, new("FieldDiscovery", entry.ObservationId, entry.ContentHash),
                "Point source event recorded independently from repair result review.", entry.ActorId)));
        }
        var policyPoints = db.Set<FieldPolicyPointExecution>().AsNoTracking().Where(x => x.ProjectId == project &&
            (role == UserRoleCode.ProjectManager || x.State == "CONFIRMED") &&
            (x.SubjectKind == FieldPolicyPointRules.AssignedDefect ||
                db.Set<FieldDiscovery>().Any(source => source.Id == x.SourceId && source.ProjectId == project && source.State != "DRAFT")));
        var policyEntries = await (from entry in db.Set<FieldPolicyPointEntry>().AsNoTracking()
                                   join point in policyPoints on entry.PointId equals point.Id
                                   where entry.ProjectId == project && (role == UserRoleCode.ProjectManager || entry.Kind == "CONFIRMED") &&
                                       (filters.From == null || entry.RecordedAt >= filters.From) &&
                                       (filters.To == null || entry.RecordedAt < filters.To)
                                   select entry).ToArrayAsync(token);
        extra.AddRange(policyEntries.Select(entry => new ReportingTimelineItemFact(entry.Id, entry.RecordedAt, null,
            "FIELD_POINT." + entry.Kind, new("FieldRepairPoint", entry.PointId, entry.ContentHash),
            "Policy point event; original measurement/source and execution remain separately auditable.", entry.ActorId)));
        var groups = db.Set<NormalDispatchGroup>().AsNoTracking().Where(x => x.ProjectId == project);
        var groupAudits = await db.AuditLogs.AsNoTracking().Where(x => x.EntityType == "NormalDispatchGroup" &&
            groups.Any(g => g.Id == x.EntityId) && (filters.From == null || x.OccurredAtUtc >= filters.From) &&
            (filters.To == null || x.OccurredAtUtc < filters.To)).ToArrayAsync(token);
        extra.AddRange(groupAudits.Select(entry => new ReportingTimelineItemFact(entry.Id, entry.OccurredAtUtc, null,
            entry.EventType, new("NormalDispatchGroup", entry.EntityId, entry.Id.ToString("N")),
            "NORMAL coordination event; individual repair results remain independent.", entry.ActorUserId)));
        return old.Concat(await ResolveTimelineActorsAsync(extra.ToArray(), token)).ToArray();
    }
}
