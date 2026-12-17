using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Reports;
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
                input.Sort,
                input.Ready,
                input.Limit,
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
            if (input.Ready is bool ready)
            {
                // B4 readiness depends on revision, evidence and link checks. Use the same resolver as the row.
                var candidates = await query.Where(x => !x.historical && x.sourceRouteId != null)
                    .Select(x => new { x.point, x.Version }).ToArrayAsync(ct);
                var readyIds = new List<Guid>();
                foreach (var chunk in candidates.Chunk(200))
                {
                    var ids = chunk.Select(x => x.point.Id).ToArray();
                    var active = (await B4FieldSources.ReadAsync(db, projectId, ids, ct)).ToDictionary(x => x.PointId);
                    foreach (var row in chunk)
                        if (ResolvePoint(row.point, row.Version, active.GetValueOrDefault(row.point.Id)).Ready)
                            readyIds.Add(row.point.Id);
                }
                query = ready ? query.Where(x => readyIds.Contains(x.point.Id))
                    : query.Where(x => !readyIds.Contains(x.point.Id));
            }
            var distinctCases = await query.Select(x => x.point.CaseId).Distinct().CountAsync(ct);
            var rows = await CaseListOrder.PageAsync(db, query.Select(x => new CaseListOrder
            { Id = x.point.Id, CaseId = x.point.CaseId, ReportId = x.point.ReportId, At = x.point.CreatedAt }),
                input.Sort, "queuedAt", after?.Id, after?.At, input.Limit + 1, ct);
            var pageIds = rows.Take(input.Limit).Select(x => x.Id).ToArray();
            if (pageIds.Length == 0) return new([], null, distinctCases);
            var matched = await query.Where(x => pageIds.Contains(x.point.Id)).ToDictionaryAsync(x => x.point.Id, ct);
            var page = pageIds.Select(id => matched[id]).ToArray();
            var counts = await ReportCountsAsync(page.Select(x => x.point.CaseId).Distinct().ToArray(), ct);
            var photos = await PhotosAsync(page.Where(x => !x.historical).Select(x => x.point.ReportId).Distinct().ToArray(), ct);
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
                var result = row.historical ? null : ResolvePoint(point, row.Version, source);
                var photo = row.historical ? null : photos[point.ReportId].FirstOrDefault(x => x.Id == point.EvidenceId);
                return new VerificationOperationsItem(point.Id, point.CaseId, point.ReportId, projectId, routeId,
                    new(point.Latitude, point.Longitude, point.AccuracyMeters), result?.Version, result?.Ready ?? false,
                    row.historical ? "historical" : result?.Reports[0].Points[0].MissingReason,
                    point.RoadSectionVersionId, possible, state, row.historical, point.CreatedAt,
                    caseCodes.GetValueOrDefault(point.CaseId), reportCodes.GetValueOrDefault(point.ReportId),
                    photo?.FileId, photo?.Id, counts.GetValueOrDefault(point.CaseId));
            }).ToArray();
            var last = page[^1];
            return new(items, rows.Length > input.Limit ? RoutingOperationsCursor.Encode(codec, actor, purpose, binding,
                new(last.point.Id, last.point.CreatedAt)) : null, distinctCases);
        }, ct);

    public Task<RoutingOperationsPage> SearchReporterAsync(Guid actor, UserRoleCode role, string? input,
        int limit, string? cursor, CancellationToken ct, string? sort = null)
        => InReadAsync<RoutingOperationsPage>(async () =>
        {
            await GuardAsync(actor, role, null, (_, _) => Task.FromResult(false), ct);
            CheckLimit(limit);
            var search = NormalizeIdSearch(input);
            const string purpose = "operations.routing-inbox.v1";
            var binding = new { search, sort, limit };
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
            var rows = await CaseListOrder.PageAsync(db, query.Select(x => new CaseListOrder
            { Id = x.Id, CaseId = x.CaseId, ReportId = x.ReportId, At = x.StartedAt }),
                sort, "queuedAt", after?.Id, after?.At, limit + 1, ct);
            var page = rows.Take(limit).ToArray();
            if (page.Length == 0) return new([], null);
            var pageIds = page.Select(x => x.Id).ToArray();
            var versions = await query.Where(x => pageIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id, x => x.Version, ct);
            var counts = await ReportCountsAsync(page.Select(x => x.CaseId).Distinct().ToArray(), ct);
            var ids = page.Select(row => row.ReportId).ToArray();
            var caseCodes = await DisplayCodes.MapAsync(db, "CASE", page.Select(row => row.CaseId), ct);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", page.Select(row => row.ReportId), ct);
            var reports = await ReporterEvidenceQuery().Where(report => ids.Contains(report.Id)).ToDictionaryAsync(r => r.Id, ct);
            var photos = await VerifiedPhotosAsync(reports.Values, ct);
            var items = page.Select(row =>
            {
                var evidence = SelectReporterEvidence(OrderedReporterEvidence(reports[row.ReportId]))?.CaptureMetadata;
                var photo = photos[row.ReportId].FirstOrDefault();
                return new RoutingOperationsItem(row.ReportId, row.CaseId,
                    new(evidence?.Latitude, evidence?.Longitude, evidence?.AccuracyMeters),
                    Convert.ToBase64String(versions[row.Id]), "AWAITING_ROUTING", row.At,
                    caseCodes.GetValueOrDefault(row.CaseId), reportCodes.GetValueOrDefault(row.ReportId),
                    photo?.FileId, photo?.Id, counts.GetValueOrDefault(row.CaseId));
            }).ToArray();
            return new(items, rows.Length > limit ? RoutingOperationsCursor.Encode(codec, actor, purpose, binding,
                new(page[^1].Id, page[^1].At)) : null);
        }, ct);

    private static CaseVerification ResolvePoint(ReporterVerificationPoint point, byte[] version, B4FieldSource? source) =>
        CaseVerification.Resolve(point.CaseId, point.ProjectId, point.RoadSectionVersionId, Convert.ToBase64String(version),
            [point.ReportId], [B4Verification.ToPoint(point, source)]);

    private Task<Dictionary<Guid, int>> ReportCountsAsync(Guid[] ids, CancellationToken ct) =>
        db.Set<HuyCaseReportLink>().Where(x => ids.Contains(x.CaseId) && x.EndedAt == null)
            .GroupBy(x => x.CaseId).Select(g => new { Id = g.Key, Count = g.Count() })
            .ToDictionaryAsync(x => x.Id, x => x.Count, ct);

    private async Task<ILookup<Guid, ReportEvidence>> PhotosAsync(Guid[] ids, CancellationToken ct) =>
        await VerifiedPhotosAsync(await ReporterEvidenceQuery().Where(x => ids.Contains(x.Id)).ToArrayAsync(ct), ct);

    private async Task<ILookup<Guid, ReportEvidence>> VerifiedPhotosAsync(IEnumerable<Report> reports, CancellationToken ct)
    {
        var candidates = reports.SelectMany(report => OrderedReporterEvidence(report)
            .Select(photo => new { report.Id, report.ReporterUserId, Photo = photo })).ToArray();
        var ids = candidates.Select(x => x.Photo.FileId).Distinct().ToArray();
        var valid = await (from stored in db.Files.AsNoTracking()
                           join scope in db.FileScopes on stored.Id equals scope.FileId
                           join upload in db.UploadSessions on stored.Id equals upload.FileId
                           where ids.Contains(stored.Id) && upload.SupersededByUploadId == null &&
                               upload.Status == UploadSessionStatus.Verified && scope.ProjectId == null && scope.TargetId == null &&
                               scope.Purpose == "REPORT_PHOTO" && upload.Purpose == "REPORT_PHOTO" &&
                               stored.UploadedByUserId == scope.OwnerUserId && scope.OwnerUserId == upload.OwnerUserId &&
                               stored.StorageUri == upload.ObjectKey && stored.MimeType == upload.MediaType &&
                               (stored.MimeType == "image/jpeg" || stored.MimeType == "image/png")
                           select new { stored.Id, upload.OwnerUserId, upload.RowVersion }).ToArrayAsync(ct);
        var current = valid.Select(x => (x.Id, x.OwnerUserId, Convert.ToBase64String(x.RowVersion))).ToHashSet();
        return candidates.Where(x => current.Contains((x.Photo.FileId, x.ReporterUserId, x.Photo.FileVersion)))
            .ToLookup(x => x.Id, x => x.Photo);
    }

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