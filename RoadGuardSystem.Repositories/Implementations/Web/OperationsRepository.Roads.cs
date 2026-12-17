using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Spatial;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed class DefectRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid? RoadSectionId { get; set; }
        public Guid? RoadSectionVersionId { get; set; }
        public string TypeCode { get; set; } = "";
        public string? TypeName { get; set; }
        public double? FromM { get; set; }
        public byte Severity { get; set; }
        public byte Status { get; set; }
        public DateTimeOffset? ReportedAt { get; set; }
    }

    private sealed record DefectRoute(Guid RoadSectionVersionId, Guid RouteId);

    public async Task<OperationsSlice<OperationsDefect>> DefectsAsync(OperationsScope scope, OperationsDefectsQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        await RequireTablesAsync(token, "Defects", "CrewTaskRouteSections", "DefectSourceLinks", "SourceDecisions");
        var project = scope.ProjectIds[0];
        var pattern = SearchPattern(query.Search);
        var displayId = await DisplayCodes.FindAsync(db, "DEFECT", project, query.Search, token);
        var exactId = SearchId(query.Search);
        var rows = db.Database.SqlQuery<DefectRow>($"""
            SELECT d.Id, d.ProjectId, road.Id AS RoadSectionId, d.RoadSectionVersionId,
                d.DefectTypeCode AS TypeCode, types.Name AS TypeName, CAST(COALESCE(d.Severity,0) AS tinyint) AS Severity, d.Status,
                (SELECT MIN(s.FromM) FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=d.ProjectId
                    AND s.RouteId={query.RouteId} AND s.RoadSectionVersionId=d.RoadSectionVersionId) AS FromM,
                d.ReportedAt, 4-COALESCE(d.Severity,0) AS SortRank,
                COALESCE(d.ReportedAt,CAST('9999-12-31T23:59:59.9999999+00:00' AS datetimeoffset)) AS SortAt, 0 AS SourceOrder
            FROM dbo.Defects d
            LEFT JOIN dbo.RoadSectionVersions v ON v.Id=d.RoadSectionVersionId
            LEFT JOIN dbo.RoadSections road ON road.Id=v.RoadSectionId AND road.ProjectId=d.ProjectId
            LEFT JOIN dbo.DefectTypes types ON types.Code=d.DefectTypeCode
            WHERE d.ProjectId={project} AND d.Status IN (2,4,5) AND d.DefectTypeCode<>'REPAIR_PATCH'
                AND ({query.RouteId} IS NULL OR EXISTS (
                    SELECT 1 FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=d.ProjectId
                        AND s.RoadSectionVersionId=d.RoadSectionVersionId AND s.RouteId={query.RouteId}
                ))
                AND ({exactId} IS NULL OR d.Id={exactId})
                AND ({exactId} IS NOT NULL OR {pattern} IS NULL OR d.Id={displayId}
                    OR CONVERT(nvarchar(36),d.Id) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(d.DefectTypeCode COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(types.Name COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(road.Name COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(road.Code COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~')
            """);
        var segmentLinks = from link in db.Set<HuyDefectSourceLink>().AsNoTracking()
                           join decision in db.SourceDecisions.AsNoTracking() on link.DecisionId equals decision.Id
                           where link.ProjectId == project && link.EndedAt == null &&
                                 decision.Classification != null && decision.Classification.SegmentId != null
                           select new { link.DefectId, SegmentId = decision.Classification!.SegmentId!.Value };
        if (query.SegmentId is Guid segment)
            rows = rows.Where(row => segmentLinks.Any(link => link.DefectId == row.Id && link.SegmentId == segment));
        if (query.RoadSectionId is Guid section)
            rows = rows.Where(row => row.RoadSectionId == section);
        if (query.TypeCode is string type)
            rows = rows.Where(row => EF.Functions.Collate(row.TypeCode, "Latin1_General_100_CI_AS") == type);
        if (query.Severity is string severityCode)
        {
            var severity = (byte)Enum.Parse<DefectSeverity>(severityCode, true);
            rows = rows.Where(row => row.Severity == severity);
        }
        if (query.Status is string statusCode)
        {
            var status = (byte)Enum.Parse<DefectStatus>(statusCode, true);
            rows = rows.Where(row => row.Status == status);
        }
        if (query.From is DateTimeOffset from)
            rows = rows.Where(row => row.ReportedAt >= from);
        if (query.To is DateTimeOffset to)
            rows = rows.Where(row => row.ReportedAt < to);

        var (page, next) = await SearchPageAsync(rows, scope, query, after, "DEFECT",
            rows.Select(row => new SortRow<DefectRow> { Row = row, Number = query.Sort == "FROMMASC" || query.Sort == "FROMMDESC" ? row.FromM : row.Severity == 0 ? null : (double?)row.Severity }), token);
        var previews = await PreviewsAsync(scope, page.Select(row => new PreviewTarget(row.ProjectId, row.Id, DefectId: row.Id)), token);
        var codes = await DisplayCodes.MapAsync(db, "DEFECT", page.Select(row => row.Id), token);
        if (page.Length == 0)
            return Empty<OperationsDefect>();

        var ids = page.Select(row => row.Id).ToArray();
        var geometry = await db.Defects.AsNoTracking().Where(row => row.ProjectId == project && ids.Contains(row.Id))
            .Select(row => new { row.Id, row.Geometry }).ToDictionaryAsync(row => row.Id, row => row.Geometry, token);
        var versions = JsonSerializer.Serialize(page.Select(row => row.RoadSectionVersionId).OfType<Guid>().Distinct());
        var routes = await db.Database.SqlQuery<DefectRoute>($"""
            SELECT s.RoadSectionVersionId,s.RouteId FROM dbo.CrewTaskRouteSections s
            JOIN OPENJSON({versions}) WITH (Id uniqueidentifier '$') v ON v.Id=s.RoadSectionVersionId
            WHERE s.ProjectId={project}
            """).OrderBy(row => row.RouteId).ToArrayAsync(token);
        var byVersion = routes.ToLookup(row => row.RoadSectionVersionId);
        var matchedSegments = await segmentLinks.Where(link => ids.Contains(link.DefectId))
            .Distinct().OrderBy(link => link.SegmentId).ToArrayAsync(token);
        var byDefect = matchedSegments.ToLookup(link => link.DefectId, link => link.SegmentId);
        return new(page.Select(row =>
        {
            var coordinates = geometry.GetValueOrDefault(row.Id) is Point { IsEmpty: false } point
                ? Wgs84DisplayProjection.Coordinates(point.Coordinate, point.SRID) : null;
            return new OperationsDefect(row.Id, row.ProjectId, row.RoadSectionId, row.RoadSectionVersionId,
                row.RoadSectionVersionId is Guid version ? byVersion[version].Select(route => route.RouteId).ToArray() : [],
                byDefect[row.Id].ToArray(), row.TypeCode, row.TypeName, ((DefectSeverity)row.Severity).ToString().ToUpperInvariant(),
                ((DefectStatus)row.Status).ToString().ToUpperInvariant(), row.ReportedAt, coordinates, codes.GetValueOrDefault(row.Id), previews.GetValueOrDefault(row.Id));
        }).ToArray(), next);
    }

    private sealed class RouteRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public string? RouteName { get; set; }
        public string GeometryVersion { get; set; } = "";
        public DateTimeOffset WarrantyEndsAt { get; set; }
        public string HoldsJson { get; set; } = "[]";
    }

    private sealed record RouteSectionRow(Guid RouteId, int Ordinal, Guid RoadSectionId, Guid RoadSectionVersionId,
        string Code, string? Name, double FromM, double ToM);
    private sealed record HoldRow(Guid TaskId, Guid HoldingRouteId);
    private sealed record SectionOverlap(Guid RouteId, Guid HoldingRouteId, Guid RoadSectionId);

    public async Task<OperationsSlice<OperationsRoute>> RoutesAsync(OperationsScope scope, OperationsRoutesQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        await RequireTablesAsync(token, "CrewTaskRoutes", "CrewTaskRouteSections", "CrewTaskRouteHolds");
        var project = scope.ProjectIds[0];
        var pattern = SearchPattern(query.Search);
        var exactId = SearchId(query.Search);
        var rows = db.Database.SqlQuery<RouteRow>($"""
            SELECT r.Id, r.ProjectId, r.GeometryVersion, r.WarrantyEndsAt,
                (SELECT road.Name FROM dbo.CrewTaskRouteSections s JOIN dbo.RoadSections road
                    ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
                    WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id AND s.Ordinal=0) AS RouteName, holds.HoldsJson,
                0 AS SortRank, CAST('0001-01-01T00:00:00+00:00' AS datetimeoffset) AS SortAt, 0 AS SourceOrder
            FROM dbo.CrewTaskRoutes r
            CROSS APPLY (
                SELECT COALESCE((
                    SELECT h.TaskId, h.RouteId AS HoldingRouteId
                    FROM dbo.CrewTaskRouteHolds h
                    JOIN dbo.CrewTaskRoutes activeRoute ON activeRoute.ProjectId=h.ProjectId AND activeRoute.Id=h.RouteId
                    WHERE h.ProjectId=r.ProjectId AND (h.RouteId=r.Id OR (
                        (r.GeometryVersion LIKE 'r4-%' OR activeRoute.GeometryVersion LIKE 'r4-%')
                        AND EXISTS (
                            SELECT 1 FROM dbo.CrewTaskRouteSections a
                            JOIN dbo.CrewTaskRouteSections b ON a.ProjectId=b.ProjectId AND a.RoadSectionId=b.RoadSectionId
                            WHERE a.ProjectId=h.ProjectId AND a.RouteId=h.RouteId AND b.RouteId=r.Id
                        )))
                    ORDER BY CASE WHEN h.RouteId=r.Id THEN 0 ELSE 1 END,h.TaskId
                    FOR JSON PATH
                ), N'[]') AS HoldsJson
            ) holds
            WHERE r.ProjectId={project}
                AND EXISTS (SELECT 1 FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id AND s.Ordinal=0)
                AND ({query.Locked} IS NULL OR CAST(CASE WHEN holds.HoldsJson=N'[]' THEN 0 ELSE 1 END AS bit)={query.Locked})
                AND ({query.HoldingTaskId} IS NULL OR EXISTS (
                    SELECT 1 FROM OPENJSON(holds.HoldsJson) WITH (TaskId uniqueidentifier '$.TaskId') h WHERE h.TaskId={query.HoldingTaskId}
                ))
                AND ({exactId} IS NULL OR r.Id={exactId} OR EXISTS (
                    SELECT 1 FROM OPENJSON(holds.HoldsJson) WITH (TaskId uniqueidentifier '$.TaskId') h WHERE h.TaskId={exactId}
                ))
                AND ({exactId} IS NOT NULL OR {pattern} IS NULL
                    OR CONVERT(nvarchar(36),r.Id) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR EXISTS (
                        SELECT 1 FROM OPENJSON(holds.HoldsJson) WITH (TaskId nvarchar(36) '$.TaskId') h
                        WHERE h.TaskId COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    )
                    OR EXISTS (
                        SELECT 1 FROM dbo.CrewTaskRouteSections s JOIN dbo.RoadSections road
                        ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
                        WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id
                            AND (REPLACE(REPLACE(road.Name COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                            OR REPLACE(REPLACE(road.Code COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~')
                    ))
            """);
        var (page, next) = await SearchPageAsync(rows, scope, query, after, "ROUTE",
            rows.Select(row => new SortRow<RouteRow> { Row = row, Text = row.RouteName }), token);
        if (page.Length == 0)
            return Empty<OperationsRoute>();

        var ids = JsonSerializer.Serialize(page.Select(row => row.Id));
        var sections = await db.Database.SqlQuery<RouteSectionRow>($"""
            SELECT s.RouteId,s.Ordinal,s.RoadSectionId,s.RoadSectionVersionId,road.Code,road.Name,s.FromM,s.ToM
            FROM OPENJSON({ids}) WITH (Id uniqueidentifier '$') selected
            JOIN dbo.CrewTaskRouteSections s ON s.ProjectId={project} AND s.RouteId=selected.Id
            JOIN dbo.RoadSections road ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
            """).OrderBy(row => row.Ordinal).ToArrayAsync(token);
        var overlaps = await db.Database.SqlQuery<SectionOverlap>($"""
            SELECT s.RouteId,held.RouteId AS HoldingRouteId,s.RoadSectionId
            FROM OPENJSON({ids}) WITH (Id uniqueidentifier '$') selected
            JOIN dbo.CrewTaskRouteSections s ON s.ProjectId={project} AND s.RouteId=selected.Id
            JOIN dbo.CrewTaskRouteSections held ON held.ProjectId=s.ProjectId AND held.RoadSectionId=s.RoadSectionId
            JOIN dbo.CrewTaskRouteHolds h ON h.ProjectId=held.ProjectId AND h.RouteId=held.RouteId
            """).OrderBy(row => row.RoadSectionId).ToArrayAsync(token);
        var sectionsByRoute = sections.ToLookup(row => row.RouteId);
        var overlapByPair = overlaps.ToLookup(row => (row.RouteId, row.HoldingRouteId));
        var holdsByRoute = page.ToDictionary(row => row.Id, row => ReadJson<HoldRow>(row.HoldsJson));
        var taskCodes = await DisplayCodes.MapAsync(db, "TASK", holdsByRoute.Values.SelectMany(holds => holds)
            .Select(hold => hold.TaskId), token);
        return new(page.Select(row =>
        {
            var holds = holdsByRoute[row.Id].Select(hold =>
                new OperationsRouteHold(hold.TaskId, hold.HoldingRouteId,
                    overlapByPair[(row.Id, hold.HoldingRouteId)].Select(overlap => overlap.RoadSectionId).ToArray(),
                    taskCodes.GetValueOrDefault(hold.TaskId))).ToArray();
            return new OperationsRoute(row.Id, row.ProjectId, row.GeometryVersion, row.WarrantyEndsAt, holds.Length > 0,
                holds.FirstOrDefault()?.TaskId, sectionsByRoute[row.Id].Select(section => new OperationsRouteSection(
                    section.Ordinal, section.RoadSectionId, section.RoadSectionVersionId, section.Code, section.Name,
                    section.FromM, section.ToM)).ToArray(), holds, holds.FirstOrDefault()?.TaskCode, row.RouteName);
        }).ToArray(), next);
    }
}
