using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Routing;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

public sealed partial class RoutingMapRepository
{
    private sealed record RouteSection(Guid RoadSectionVersionId, Guid RouteId);

    public Task<ReporterVerificationInboxPage> VerificationInboxAsync(Guid actor, UserRoleCode role, Guid projectId,
        int limit, string? cursor, Func<Guid, CancellationToken, Task<bool>> access, CancellationToken token)
        => InReadAsync<ReporterVerificationInboxPage>(async () =>
        {
            if (role != UserRoleCode.ProjectManager) Fail(403, "access_forbidden");
            await cases.GuardAsync(actor, role, [], projectId, access, token);
            CheckLimit(limit);
            if (!await ReporterVerificationPoint.IsAvailableAsync(db, token)) Fail(503, "service_unavailable");
            const string scope = "verification-inbox.v1";
            var filter = Hash(new { projectId, limit });
            var after = DecodeCursor(cursor, actor, scope, filter, scope);
            var rows = await (from p in db.Set<ReporterVerificationPoint>().AsNoTracking()
                              join link in db.Set<HuyCaseReportLink>() on new { p.CaseId, p.ReportId } equals new { link.CaseId, link.ReportId }
                              join c in db.IncidentCases on p.CaseId equals c.Id
                              where link.EndedAt == null && c.ProjectId == projectId && p.ProjectId == projectId &&
                                  (c.Status == IncidentCaseStatus.Open || c.Status == IncidentCaseStatus.AwaitingEvidence) &&
                                  (after == null || p.Id.CompareTo(after.Value) > 0)
                              orderby p.Id
                              select new { p, Version = EF.Property<byte[]>(c, "RowVersion") })
                .Take(limit + 1).ToArrayAsync(token);
            var page = rows.Take(limit).ToArray();
            if (page.Length == 0) return new([], null);
            var sources = (await B4FieldSources.ReadAsync(db, projectId, page.Select(r => r.p.Id).ToArray(), token))
                .ToDictionary(s => s.PointId);
            var sectionIds = page.Select(row => row.p.RoadSectionVersionId).Distinct().ToArray();
            RouteSection[] mappings = await CrewTaskRouteResolver.HasSchemaAsync(db, token)
                ? await db.Database.SqlQuery<RouteSection>($"""
                    SELECT RoadSectionVersionId,RouteId FROM dbo.CrewTaskRouteSections WHERE ProjectId={projectId}
                    """).Where(s => sectionIds.Contains(s.RoadSectionVersionId)).ToArrayAsync(token) : [];
            var caseCodes = await DisplayCodes.MapAsync(db, "CASE", page.Select(row => row.p.CaseId), token);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", page.Select(row => row.p.ReportId), token);
            var items = page.Select(row =>
            {
                var p = row.p;
                var source = sources.GetValueOrDefault(p.Id);
                var resolved = CaseVerification.Resolve(p.CaseId, projectId, p.RoadSectionVersionId,
                    Convert.ToBase64String(row.Version), [p.ReportId], [B4Verification.ToPoint(p, source)]);
                var routes = mappings.Where(m => m.RoadSectionVersionId == p.RoadSectionVersionId)
                    .Select(m => m.RouteId).Distinct().Order().ToArray();
                return new ReporterVerificationInboxItem(p.Id, p.CaseId, p.ReportId, projectId,
                    source?.RouteId ?? (routes.Length == 1 ? routes[0] : null),
                    new(p.Latitude, p.Longitude, p.AccuracyMeters), resolved.Version, resolved.Ready,
                    resolved.Reports[0].Points[0].MissingReason, p.RoadSectionVersionId, routes,
                    caseCodes.GetValueOrDefault(p.CaseId), reportCodes.GetValueOrDefault(p.ReportId));
            }).ToArray();
            return new(items, rows.Length > limit ? EncodeCursor(actor, scope, filter, scope, page[^1].p.Id) : null);
        }, token);

    public Task<ReporterVerificationView> VerificationAsync(Guid actor, UserRoleCode role, Guid caseId,
        Func<Guid, CancellationToken, Task<bool>> access, CancellationToken token)
        => InReadAsync<ReporterVerificationView>(async () =>
        {
            if (role != UserRoleCode.ProjectManager) Fail(403, "access_forbidden");
            await cases.GuardAsync(actor, role, [caseId], null, access, token);
            var incident = await db.IncidentCases.SingleAsync(c => c.Id == caseId, token);
            if (!await ReporterVerificationPoint.IsAvailableAsync(db, token)) Fail(503, "service_unavailable");
            var snapshot = await B4Verification.ReadAsync(db, incident, ReporterCaseVersion(incident), token);
            var codes = await DisplayCodes.MapAsync(db, "REPORT", snapshot.View.Reports.Select(r => r.ReportId), token);
            return snapshot.View with
            {
                CaseCode = await DisplayCodes.GetAsync(db, "CASE", caseId, token),
                Reports = snapshot.View.Reports.Select(r => r with { ReportCode = codes.GetValueOrDefault(r.ReportId) }).ToArray()
            };
        }, token);
}

internal sealed record B4Verification(CaseVerification Decision, ReporterVerificationView View, IReadOnlyCollection<B4FieldSource> Sources)
{
    internal static CaseVerificationPoint ToPoint(ReporterVerificationPoint p, B4FieldSource? source) =>
        new(p.ReportId, p.Id, 1, source is null ? [] :
            [new(p.Id, CaseVerificationMethod.Field, source.TaskId, source.ResultId == Guid.Empty ? null : source.ResultId,
                source.Outcome, source.Reason, source.DefectId, source.Evidence, source.Version, source.BlockedReason)]);

    internal static async Task<B4Verification> ReadAsync(RoadGuardDbContext db, IncidentCase incident, string version, CancellationToken ct)
    {
        var project = incident.ProjectId ?? throw new CaseWorkflowException(409, "source_not_ready");
        var reports = await db.Set<HuyCaseReportLink>().Where(l => l.CaseId == incident.Id && l.EndedAt == null)
            .Select(l => l.ReportId).ToArrayAsync(ct);
        if (!reports.Order().SequenceEqual(incident.ActiveReportIds.Order())) throw new CaseWorkflowException(409, "reference_scope_conflict");
        var points = await db.Set<ReporterVerificationPoint>().AsNoTracking().Where(p => p.CaseId == incident.Id &&
            p.ProjectId == project && reports.Contains(p.ReportId)).OrderBy(p => p.Id).ToArrayAsync(ct);
        if (points.Length == 0) throw new CaseWorkflowException(409, "source_not_ready");
        var sources = (await B4FieldSources.ReadAsync(db, project, points.Select(p => p.Id).ToArray(), ct)).ToDictionary(s => s.PointId);
        var routes = sources.Values.Select(s => s.RouteId).Distinct().ToArray();
        var route = routes.Length == 1 ? routes[0] : (Guid?)null;
        var decision = CaseVerification.Resolve(incident.Id, project, route ?? points[0].RoadSectionVersionId, version,
            reports, points.Select(p => ToPoint(p, sources.GetValueOrDefault(p.Id))));
        var index = points.ToDictionary(p => p.Id);
        var groups = decision.Reports.Select(r => new ReporterVerificationGroup(r.ReportId, r.Ready,
            r.Points.Select(item =>
            {
                var point = index[item.PointId];
                var source = sources.GetValueOrDefault(item.PointId);
                return new ReporterPointResult(point.Id, new(point.Latitude, point.Longitude, point.AccuracyMeters),
                    item.Ready, item.MissingReason, source?.ResultId == Guid.Empty ? null : source?.ResultId, source?.TaskId,
                    source?.Outcome, source?.Reason, source is null ? [] : [point.Id], item.DefectIds, item.EvidenceIds,
                    source?.Evidence.Select(e => new ReporterFieldPhoto(point.Id, e.FileId, e.EvidenceId)).ToArray() ?? [],
                    point.RoadSectionVersionId);
            }).ToArray())).ToArray();
        var outcome = decision.SuggestedOutcome switch
        {
            CaseConclusionOutcome.Confirmed => "CONFIRMED",
            CaseConclusionOutcome.NoDefect => "NO_DEFECT",
            _ => "NEEDS_EVIDENCE"
        };
        return new(decision, new(incident.Id, project, route, decision.Version, decision.Ready, decision.ReadyPoints,
            decision.TotalPoints, outcome, decision.DefectIds, decision.EvidenceIds, groups), sources.Values);
    }
}
