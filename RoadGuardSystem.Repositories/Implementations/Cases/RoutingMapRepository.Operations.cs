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
    public Task<VerificationOperationsPage> SearchVerificationAsync(Guid actor, UserRoleCode role, Guid projectId,
        VerificationOperationsQuery input, Func<Guid, CancellationToken, Task<bool>> access, CancellationToken ct)
        => InReadAsync<VerificationOperationsPage>(async () =>
        {
            if (role != UserRoleCode.ProjectManager) Fail(403, "access_forbidden");
            await cases.GuardAsync(actor, role, [], projectId, access, ct);
            CheckLimit(input.Limit);
            var search = NormalizeIdSearch(input.Search);
            var status = input.Status?.Trim().ToUpperInvariant();
            var caseStatus = status switch
            {
                null or "" => (IncidentCaseStatus?)null,
                "OPEN" => IncidentCaseStatus.Open,
                "AWAITING_EVIDENCE" => IncidentCaseStatus.AwaitingEvidence,
                "CONCLUDED" => IncidentCaseStatus.Concluded,
                "LINKED" => IncidentCaseStatus.Linked,
                _ => throw new CaseWorkflowException(400, "validation_error")
            };
            var history = input.History?.Trim().ToUpperInvariant();
            if (history is not (null or "" or "ACTIVE" or "HISTORICAL" or "ALL") ||
                input.RouteId == Guid.Empty || input.From >= input.To)
                Fail(400, "validation_error");
            history = string.IsNullOrEmpty(history) ? "ACTIVE" : history;

            const string purpose = "operations.verification-inbox.v1";
            var binding = new
            {
                projectId,
                search,
                caseStatus,
                history,
                input.RouteId,
                From = input.From?.ToUniversalTime(),
                To = input.To?.ToUniversalTime()
            };
            if (!RoutingOperationsCursor.TryDecode(codec, input.Cursor, actor, purpose, binding, out var after))
                Fail(400, "invalid_cursor");
            if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) Fail(503, "service_unavailable");

            var mappings = await CrewTaskRouteResolver.HasSchemaAsync(db, ct)
                ? db.Database.SqlQuery<RouteSection>($"""
                    SELECT RoadSectionVersionId,RouteId FROM dbo.CrewTaskRouteSections WHERE ProjectId={projectId}
                    """) : null;
            var query = from point in db.Set<ReporterVerificationPoint>().AsNoTracking()
                        join incident in db.IncidentCases on point.CaseId equals incident.Id
                        where incident.ProjectId == projectId && point.ProjectId == projectId &&
                            db.Set<HuyCaseReportLink>().Any(link => link.CaseId == point.CaseId && link.ReportId == point.ReportId)
                        let active = db.Set<HuyCaseReportLink>().Any(link => link.CaseId == point.CaseId &&
                            link.ReportId == point.ReportId && link.EndedAt == null)
                        let historical = !active || (incident.Status != IncidentCaseStatus.Open &&
                            incident.Status != IncidentCaseStatus.AwaitingEvidence)
                        let sourceRouteId = db.Set<ReporterFieldSource>().Where(s => s.PointId == point.Id)
                            .OrderByDescending(s => s.Revision).Select(s => (Guid?)s.RouteId).FirstOrDefault()
                        select new
                        {
                            point,
                            historical,
                            incident.Status,
                            sourceRouteId,
                            Version = EF.Property<byte[]>(incident, "RowVersion")
                        };

            if (history == "ACTIVE") query = query.Where(row => !row.historical);
            if (history == "HISTORICAL") query = query.Where(row => row.historical);
            if (caseStatus is { } selectedStatus) query = query.Where(row => row.Status == selectedStatus);
            if (search is not null)
            {
                var codes = await MatchingCodesAsync(search, ct);
                query = query.Where(row => row.point.CaseId == codes.Case || row.point.ReportId == codes.Report ||
                    EF.Functions.Collate(row.point.CaseId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(search) ||
                    EF.Functions.Collate(row.point.ReportId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(search));
            }
            if (input.From is { } from) query = query.Where(row => row.point.CreatedAt >= from);
            if (input.To is { } to) query = query.Where(row => row.point.CreatedAt < to);
            if (input.RouteId is { } route)
            {
                query = mappings is null ? query.Where(row => row.sourceRouteId == route)
                    : query.Where(row => row.sourceRouteId == route || row.sourceRouteId == null &&
                        mappings.Any(s => s.RoadSectionVersionId == row.point.RoadSectionVersionId && s.RouteId == route));
            }
            if (after is { At: { } at, Id: var id })
                query = query.Where(row => row.point.CreatedAt > at ||
                    row.point.CreatedAt == at && row.point.Id.CompareTo(id) > 0);

            var rows = await query.OrderBy(row => row.point.CreatedAt).ThenBy(row => row.point.Id)
                .Take(input.Limit + 1).ToArrayAsync(ct);
            var page = rows.Take(input.Limit).ToArray();
            if (page.Length == 0) return new([], null);

            var currentIds = page.Where(row => !row.historical).Select(row => row.point.Id).Distinct().ToArray();
            var sources = currentIds.Length == 0 ? new Dictionary<Guid, B4FieldSource>() :
                (await B4FieldSources.ReadAsync(db, projectId, currentIds, ct)).ToDictionary(source => source.PointId);
            var sectionIds = page.Select(row => row.point.RoadSectionVersionId).Distinct().ToArray();
            var routes = mappings is null ? [] :
                await mappings.Where(s => sectionIds.Contains(s.RoadSectionVersionId)).ToArrayAsync(ct);
            var routesBySection = routes.ToLookup(s => s.RoadSectionVersionId, s => s.RouteId);
            var caseCodes = await DisplayCodes.MapAsync(db, "CASE", page.Select(row => row.point.CaseId), ct);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", page.Select(row => row.point.ReportId), ct);
            var items = page.Select(row =>
            {
                var point = row.point;
                var source = sources.GetValueOrDefault(point.Id);
                var possible = routesBySection[point.RoadSectionVersionId].Distinct().Order().ToArray();
                var routeId = row.sourceRouteId ?? (possible.Length == 1 ? possible[0] : (Guid?)null);
                var state = row.Status == IncidentCaseStatus.AwaitingEvidence
                    ? "AWAITING_EVIDENCE" : row.Status.ToString().ToUpperInvariant();
                var caseVersion = Convert.ToBase64String(row.Version);
                var result = row.historical ? null : CaseVerification.Resolve(point.CaseId, projectId,
                    point.RoadSectionVersionId, caseVersion, [point.ReportId], [B4Verification.ToPoint(point, source)]);
                return new VerificationOperationsItem(point.Id, point.CaseId, point.ReportId, projectId, routeId,
                    new(point.Latitude, point.Longitude, point.AccuracyMeters), result?.Version, result?.Ready ?? false,
                    row.historical ? "historical" : result?.Reports[0].Points[0].MissingReason,
                    point.RoadSectionVersionId, possible, state, row.historical, point.CreatedAt,
                    caseCodes.GetValueOrDefault(point.CaseId), reportCodes.GetValueOrDefault(point.ReportId));
            }).ToArray();
            var last = page[^1];
            return new(items, rows.Length > input.Limit ? RoutingOperationsCursor.Encode(codec, actor, purpose, binding,
                new(last.point.Id, last.point.CreatedAt)) : null);
        }, ct);

    public Task<RoutingOperationsPage> SearchReporterAsync(Guid actor, UserRoleCode role, string? input,
        int limit, string? cursor, CancellationToken ct)
        => InReadAsync<RoutingOperationsPage>(async () =>
        {
            await GuardAsync(actor, role, null, (_, _) => Task.FromResult(false), ct);
            CheckLimit(limit);
            var search = NormalizeIdSearch(input);
            const string purpose = "operations.routing-inbox.v1";
            var binding = new { search };
            if (!RoutingOperationsCursor.TryDecode(codec, cursor, actor, purpose, binding, out var after))
                Fail(400, "invalid_cursor");

            var query = from link in db.Set<HuyCaseReportLink>().AsNoTracking()
                        join incident in db.IncidentCases.AsNoTracking() on link.CaseId equals incident.Id
                        where link.EndedAt == null && incident.Status == IncidentCaseStatus.Unassigned && incident.ProjectId == null
                        select new
                        {
                            link.Id,
                            link.CaseId,
                            link.ReportId,
                            link.StartedAt,
                            Version = EF.Property<byte[]>(incident, "RowVersion")
                        };
            if (await ReporterSupplementRequest.IsAvailableAsync(db, ct))
                query = query.Where(row => !db.Set<ReporterSupplementRequest>().Any(request =>
                    request.ReportId == row.ReportId && request.FulfilledAt == null));
            if (search is not null)
            {
                var codes = await MatchingCodesAsync(search, ct);
                query = query.Where(row => row.CaseId == codes.Case || row.ReportId == codes.Report ||
                    EF.Functions.Collate(row.CaseId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(search) ||
                    EF.Functions.Collate(row.ReportId.ToString().Replace("-", ""), "Latin1_General_100_CI_AS").Contains(search));
            }
            if (after is { At: { } at, Id: var id })
                query = query.Where(row => row.StartedAt > at || row.StartedAt == at && row.Id.CompareTo(id) > 0);

            var rows = await query.OrderBy(row => row.StartedAt).ThenBy(row => row.Id).Take(limit + 1).ToArrayAsync(ct);
            var page = rows.Take(limit).ToArray();
            if (page.Length == 0) return new([], null);

            var ids = page.Select(row => row.ReportId).ToArray();
            var caseCodes = await DisplayCodes.MapAsync(db, "CASE", page.Select(row => row.CaseId), ct);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", page.Select(row => row.ReportId), ct);
            var reports = await ReporterEvidenceQuery().Where(report => ids.Contains(report.Id)).ToDictionaryAsync(r => r.Id, ct);
            var items = page.Select(row =>
            {
                var evidence = SelectReporterEvidence(OrderedReporterEvidence(reports[row.ReportId]))?.CaptureMetadata;
                return new RoutingOperationsItem(row.ReportId, row.CaseId,
                    new(evidence?.Latitude, evidence?.Longitude, evidence?.AccuracyMeters),
                    Convert.ToBase64String(row.Version), "AWAITING_ROUTING", row.StartedAt,
                    caseCodes.GetValueOrDefault(row.CaseId), reportCodes.GetValueOrDefault(row.ReportId));
            }).ToArray();
            return new(items, rows.Length > limit ? RoutingOperationsCursor.Encode(codec, actor, purpose, binding,
                new(page[^1].Id, page[^1].StartedAt)) : null);
        }, ct);

    private async Task<(Guid? Case, Guid? Report)> MatchingCodesAsync(string search, CancellationToken ct)
    {
        if (search.Length != 5 || !await DisplayCodes.InstalledAsync(db, ct)) return default;
        var code = search.ToUpperInvariant();
        Task<Guid?> Match(string kind) => DisplayCodes.Query(db, kind)
            .Where(row => row.Code == code).Select(row => (Guid?)row.ObjectId).SingleOrDefaultAsync(ct);
        return (await Match("CASE"), await Match("REPORT"));
    }

    private static string? NormalizeIdSearch(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text)) return null;
        if (text.Length > 80) throw new CaseWorkflowException(400, "validation_error");
        if (text.Length == 5 && text.ToUpperInvariant().All("ABCDEFGHJKLMNPQRSTUVWXYZ23456789".Contains))
            return text.ToLowerInvariant();
        var key = text.Replace("-", "").ToLowerInvariant();
        if (key.Length == 0 || key.Any(c => !Uri.IsHexDigit(c)))
            throw new CaseWorkflowException(400, "validation_error");
        return key;
    }
}