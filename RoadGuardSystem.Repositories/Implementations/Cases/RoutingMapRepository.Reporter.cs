using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Routing;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

public sealed partial class RoutingMapRepository
{
    public Task<ReporterRoutingInboxPage> ReporterInboxAsync(Guid actor, UserRoleCode role, int limit, string? cursor, CancellationToken token)
        => InReadAsync<ReporterRoutingInboxPage>(async () =>
        {
            await GuardAsync(actor, role, null, (_, _) => Task.FromResult(false), token);
            CheckLimit(limit);
            const string cursorScope = "reporter-routing-inbox.v1";
            var filter = Hash(new { limit });
            var after = DecodeCursor(cursor, actor, cursorScope, filter, cursorScope);
            var query = from link in db.Set<HuyCaseReportLink>().AsNoTracking()
                        join incident in db.IncidentCases.AsNoTracking() on link.CaseId equals incident.Id
                        where link.EndedAt == null && incident.Status == IncidentCaseStatus.Unassigned && incident.ProjectId == null
                           && (after == null || link.Id.CompareTo(after.Value) > 0)
                        orderby link.Id
                        select new { link.Id, link.CaseId, link.ReportId, Version = EF.Property<byte[]>(incident, "RowVersion") };
            if (await ReporterSupplementRequest.IsAvailableAsync(db, token))
                query = (from row in query
                         where !db.Set<ReporterSupplementRequest>().Any(request =>
                             request.ReportId == row.ReportId && request.FulfilledAt == null)
                         orderby row.Id
                         select row);
            var rows = await query.Take(limit + 1).ToArrayAsync(token);
            var page = rows.Take(limit).ToArray();
            var reportIds = page.Select(row => row.ReportId).ToArray();
            var reports = await ReporterEvidenceQuery().Where(report => reportIds.Contains(report.Id))
                .ToDictionaryAsync(report => report.Id, token);
            var caseCodes = await DisplayCodes.MapAsync(db, "CASE", page.Select(row => row.CaseId), token);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", page.Select(row => row.ReportId), token);
            var items = page.Select(row =>
            {
                var evidence = SelectReporterEvidence(OrderedReporterEvidence(reports[row.ReportId]))?.CaptureMetadata;
                return new ReporterRoutingInboxItem(row.ReportId, row.CaseId,
                    new ReporterRoutingPoint(evidence?.Latitude, evidence?.Longitude, evidence?.AccuracyMeters),
                    Convert.ToBase64String(row.Version), "AWAITING_ROUTING",
                    caseCodes.GetValueOrDefault(row.CaseId), reportCodes.GetValueOrDefault(row.ReportId));
            }).ToArray();
            return new(items, rows.Length > limit ? EncodeCursor(actor, cursorScope, filter, cursorScope, page[^1].Id) : null);
        }, token);

    public async Task GuardReporterAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid? requestedProject,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token)
    {
        if (role != UserRoleCode.Supervisor) Fail(403, "access_forbidden");
        await cases.GuardAsync(actor, role, [caseId], requestedProject, projectAccess, token);
        if (!await db.Set<HuyCaseReportLink>().AsNoTracking().AnyAsync(l => l.CaseId == caseId &&
            l.ReportId == reportId && l.EndedAt == null, token)) Fail(404, "not_found");
    }

    public Task<ReporterRoutingAssessment> AssessReporterAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token)
        => InReadAsync<ReporterRoutingAssessment>(async () =>
        {
            await GuardReporterAsync(actor, role, caseId, reportId, null, projectAccess, token);
            var (source, photoIds) = await ReporterSourceAsync(caseId, reportId, token);
            var candidates = new List<ReporterRouteCandidate>();
            if (source.LocationSource == "CAPTURE" && source.Latitude is not null && source.Longitude is not null)
            {
                Guid? after = null;
                while (true)
                {
                    var page = await ReporterRouteHeads(after, token);
                    var ids = page.Where(r => r.ProfileId is null && r.Points <= MaxVertices).Select(r => r.Id).ToArray();
                    var shapes = await db.RoadSectionVersions.AsNoTracking().Where(r => ids.Contains(r.Id))
                        .Select(r => new { r.Id, r.Geometry }).ToDictionaryAsync(r => r.Id, r => r.Geometry, token);
                    foreach (var route in page)
                        candidates.Add(AssessReporterRoute(route, source, shapes.GetValueOrDefault(route.Id)));
                    if (page.Length < ReporterRoutePageSize) break;
                    after = page[^1].Id;
                }
            }
            var evaluation = ReporterEvaluation(source, await RegistryVersionAsync(token));
            return new(source.ReportId, caseId, new(source.Latitude, source.Longitude, source.AccuracyMeters),
                source.CaseVersion, photoIds, candidates.OrderBy(r => r.CenterlineDistanceM ?? double.MaxValue).ThenBy(r => r.RouteId).ToArray(),
                source.EvidenceId, evaluation, await DisplayCodes.GetAsync(db, "CASE", caseId, token),
                await DisplayCodes.GetAsync(db, "REPORT", reportId, token));
        }, token);

    public async Task<ReporterRoutingAssigned> AssignReporterAsync(Guid actor, UserRoleCode role, Guid caseId, string expectedVersion,
        ReporterRoutingAssignment input, Guid? correlation, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Routing requires the receipt transaction.");
        await GuardReporterAsync(actor, role, caseId, input.ReportId, input.ProjectId, projectAccess, token);
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == caseId, token);
        if (ReporterCaseVersion(incident) != expectedVersion) Fail(412, "concurrency_conflict");
        if (incident.Status != IncidentCaseStatus.Unassigned || incident.ProjectId is not null) Fail(409, "case_already_assigned");

        if (await ReporterSupplementRequest.IsAvailableAsync(db, token) &&
            await db.Set<ReporterSupplementRequest>().AnyAsync(r => r.FulfilledAt == null &&
                incident.ActiveReportIds.Contains(r.ReportId), token)) Fail(409, "supplement_pending");
        var (source, _) = await ReporterSourceAsync(caseId, input.ReportId, token);
        if (input.EvaluationVersion != ReporterEvaluation(source, await RegistryVersionAsync(token)))
            Fail(412, "routing_evaluation_stale");
        if (source.LocationSource != "CAPTURE" || source.Latitude is null || source.Longitude is null || source.AccuracyMeters is not (>= 0 and <= 60))
            Fail(422, "gps_invalid");
        var route = await ReporterRouteQuery(projectId: input.ProjectId, routeId: input.RouteId).SingleOrDefaultAsync(token);
        if (route is null) throw new CaseWorkflowException(404, "not_found");
        var shape = route.ProfileId is null && route.Points <= MaxVertices
            ? await db.RoadSectionVersions.AsNoTracking().Where(r => r.Id == route.Id).Select(r => r.Geometry).SingleAsync(token)
            : null;
        // W08 assigns the whole Case. Every active report must qualify for this same route.
        var pins = new List<RoutingEvidencePin>();
        var linked = await db.Set<HuyCaseReportLink>().Where(l => l.CaseId == caseId && l.EndedAt == null)
            .Select(l => l.ReportId).ToArrayAsync(token);
        if (!linked.Order().SequenceEqual(incident.ActiveReportIds.Order())) Fail(409, "reference_scope_conflict");
        foreach (var reportId in incident.ActiveReportIds.Order())
        {
            var current = reportId == input.ReportId ? source : (await ReporterSourceAsync(caseId, reportId, token, source.CaseSourceVersion)).Source;
            if (current.LocationSource != "CAPTURE" || current.Latitude is null || current.Longitude is null || current.AccuracyMeters is not (>= 0 and <= 60))
                Fail(422, "gps_invalid");
            if (!AssessReporterRoute(route, current, shape).Eligible) Fail(422, "route_outside");
            pins.Add(current);
        }

        var now = DateTimeOffset.UtcNow;
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, token)) Fail(503, "service_unavailable");
        foreach (var current in pins)
            db.Add(new ReporterVerificationPoint
            {
                Id = Guid.NewGuid(),
                CaseId = caseId,
                ReportId = current.ReportId,
                ProjectId = input.ProjectId,
                RoadSectionVersionId = route.Id,
                ReportVersion = current.ReportVersion,
                EvidenceId = current.EvidenceId!.Value,
                Latitude = current.Latitude!.Value,
                Longitude = current.Longitude!.Value,
                AccuracyMeters = current.AccuracyMeters!.Value,
                CreatedAt = now
            });
        const string reason = "Supervisor selected the route after location validation.";
        incident.AssignProject(input.ProjectId, reason, now);
        var pin = new RoutingTriagePin(input.ReportId, source.EvidenceId, route.SectionId, input.EvaluationVersion, route.Id);
        await RecordTriageAsync(actor, new(caseId, expectedVersion, "triage", reason, ProjectId: input.ProjectId, RoutingSource: pin), token);
        db.Entry(incident).Property<long>("Revision").CurrentValue++;
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actor, now, "case_routed", "IncidentCase", caseId, null,
            System.Text.Json.JsonSerializer.Serialize(new { input.ReportId, input.ProjectId, input.RouteId }),
            reason, "case.routing.assign.v1", correlation, ["reportId", "projectId", "routeId"]));
        await db.SaveChangesAsync(token);
        return new(caseId, "ROUTED", ReporterCaseVersion(incident));
    }

    private string ReporterCaseVersion(IncidentCase caseRow)
        => Convert.ToBase64String(db.Entry(caseRow).Property<byte[]>("RowVersion").CurrentValue!);

    private async Task<(RoutingEvidencePin Source, Guid[] PhotoIds)> ReporterSourceAsync(Guid caseId, Guid reportId, CancellationToken token, string? scopeVersion = null)
    {
        var report = await ReporterEvidenceQuery().SingleAsync(r => r.Id == reportId, token);
        var evidence = OrderedReporterEvidence(report);
        var selected = SelectReporterEvidence(evidence);
        var source = await EvidenceAsync(caseId, reportId, selected?.Id, token, scopeVersion);
        return (source, evidence.Select(e => e.FileId).Distinct().ToArray());
    }

    private IQueryable<Report> ReporterEvidenceQuery() => db.Reports.AsNoTracking().AsSplitQuery().Include(r => r.OriginalEvidence)
        .Include(r => r.Supplements).ThenInclude(s => s.Evidence);

    private static ReportEvidence? SelectReporterEvidence(ReportEvidence[] evidence)
    {
        // M11 and requested M14 persist exactly one pin per submitted set. Optional
        // photos cannot move it. Legacy sets can contain manually entered positions.
        foreach (var set in evidence.GroupBy(e => e.SupplementId))
        {
            var located = set.Where(e => e.CaptureMetadata?.Latitude is not null).ToArray();
            if (located.Length == 0) continue;
            if (located.Length == 1) return located[0];
            // Never guess between live captures or resurrect a superseded, ambiguous set.
            if (set.Key != evidence[0].SupplementId) return null;
            var captures = located.Where(e => e.CaptureMetadata?.LocationSource == EvidenceLocationSource.Capture).ToArray();
            return captures.Length == 1 ? captures[0] : null;
        }
        return evidence.FirstOrDefault();
    }

    private static ReportEvidence[] OrderedReporterEvidence(Report report)
        => report.Supplements.OrderByDescending(s => s.ReceivedAt).ThenByDescending(s => s.Id)
            .SelectMany(s => OrderPhotos(s.Evidence)).Concat(OrderPhotos(report.OriginalEvidence)).ToArray();

    private static IOrderedEnumerable<ReportEvidence> OrderPhotos(IEnumerable<ReportEvidence> photos)
        => photos.OrderByDescending(e => e.CaptureMetadata?.Latitude is not null).ThenBy(e => e.Id);

    private const int ReporterRoutePageSize = 64;
    private IQueryable<RouteHead> ReporterRouteQuery(Guid? after = null, Guid? projectId = null, Guid? routeId = null)
        => from route in db.RoadSectionVersions.AsNoTracking()
           join section in db.RoadSections.AsNoTracking() on route.RoadSectionId equals section.Id
           join project in db.Projects.AsNoTracking() on section.ProjectId equals project.Id
           where route.IsCurrent && project.Status == ProjectStatus.Active
               && (after == null || route.Id.CompareTo(after.Value) > 0)
               && (projectId == null || section.ProjectId == projectId) && (routeId == null || route.Id == routeId)
           orderby route.Id
           select new RouteHead(route.Id, project.Id, project.Name, project.Status, section.Id, section.Code, section.Name,
               route.VersionNo, route.IsCurrent, route.EffectiveFrom, route.CrsProfileRevisionId, route.Geometry.NumPoints);

    private Task<RouteHead[]> ReporterRouteHeads(Guid? after, CancellationToken token)
        => ReporterRouteQuery(after: after).Take(ReporterRoutePageSize).ToArrayAsync(token);

    private static ReporterRouteCandidate AssessReporterRoute(RouteHead route, RoutingEvidencePin source, NetTopologySuite.Geometries.LineString? line)
    {
        if (line is null || !line.IsValid || line.NumPoints < 2 ||
            !SpatialConstants.IsAllowedProjectUtmSrid(line.SRID) ||
            Wgs84DisplayProjection.LineString(line, line.SRID)?.Coordinates is not double[][] vertices)
            return new(route.ProjectId, route.Id, null, false, false,
            route.SectionId, route.ProjectName, route.Code, route.Name);
        var result = CrewResultRules.AssessPinnedRoute(new((double)source.Latitude!.Value, (double)source.Longitude!.Value,
            (double?)source.AccuracyMeters), vertices.Select(x => new CrewResultCoordinate(x[1], x[0])).ToArray());
        return new(route.ProjectId, route.Id, result.DistanceMeters, result.InsideEnds, result.Eligible,
            route.SectionId, route.ProjectName, route.Code, route.Name);
    }

    private static string ReporterEvaluation(RoutingEvidencePin source, string registry)
        => Hash(new { Source = source with { CaseVersion = "" }, Registry = registry, Algorithm = "REPORTER_CORRIDOR_V1" });
}
