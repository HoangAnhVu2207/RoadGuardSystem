using System.Globalization;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Spatial;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private static Envelope Viewport(string? bbox)
    {
        var values = bbox?.Split(',').Select(part =>
            double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ? value : double.NaN).ToArray();
        if (values is not [var west, var south, var east, var north] || !values.All(double.IsFinite) ||
            west < -180 || east > 180 || south < -90 || north > 90 ||
            east <= west || north <= south || east - west > 10 || north - south > 10)
            throw new OperationsReadException(400, "validation_error");
        return new Envelope(west, east, south, north);
    }

    public async Task<OperationsSlice<DefectPin>> DefectPinsAsync(OperationsScope scope, DefectPinsQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        var bounds = Viewport(query.Bbox);
        var defects = db.Defects.AsNoTracking().Where(d => d.ProjectId.HasValue && scope.ProjectIds.Contains(d.ProjectId.Value) &&
            (d.Status == DefectStatus.Verified || d.Status == DefectStatus.Resolved || d.Status == DefectStatus.Closed)
            && d.DefectTypeCode != "REPAIR_PATCH" && d.Geometry != null);
        if (query.Status is not null)
        {
            var status = Enum.Parse<DefectStatus>(query.Status, true);
            defects = defects.Where(d => d.Status == status);
        }

        // Source points may use different engineering SRIDs. Filter projected coordinates before taking a page.
        var pins = new List<DefectPin>();
        var previous = after?.Id;
        while (pins.Count <= query.Limit)
        {
            var batch = await defects.Where(d => previous == null || d.Id.CompareTo(previous.Value) > 0)
                .OrderBy(d => d.Id).Select(d => new { d.Id, d.ProjectId, d.Geometry }).Take(256).ToArrayAsync(token);
            foreach (var row in batch)
                if (row.Geometry is Point { IsEmpty: false } point &&
                    Wgs84DisplayProjection.Coordinates(point.Coordinate, point.SRID) is [var lon, var lat] coordinates &&
                    bounds.Contains(lon, lat))
                    pins.Add(new(row.ProjectId!.Value, row.Id, null, coordinates));
            if (batch.Length < 256) break;
            previous = batch[^1].Id;
        }

        var codes = await DisplayCodes.MapAsync(db, "DEFECT", pins.Take(query.Limit).Select(x => x.DefectId), token);
        var items = pins.Take(query.Limit).Select(x => x with { DefectCode = codes.GetValueOrDefault(x.DefectId) }).ToArray();
        return new(items, pins.Count > query.Limit ? new(0, scope.AsOf, 0, items[^1].DefectId, scope.AsOf) : null);
    }

    private sealed record MapRouteRow(Guid ProjectId, Guid Id, string Centerline);

    public async Task<OperationsSlice<PortfolioRouteGeometry>> RouteGeometriesAsync(OperationsScope scope,
        RouteGeometriesQuery query, OperationsCursor? after, CancellationToken token)
    {
        var viewport = new GeometryFactory(new PrecisionModel(), 4326).ToGeometry(Viewport(query.Bbox));
        await RequireTablesAsync(token, "CrewTaskRoutes", "CrewTaskRouteSections");
        var routes = db.Database.SqlQueryRaw<MapRouteRow>("SELECT ProjectId, Id, Centerline FROM dbo.CrewTaskRoutes")
            .Where(r => scope.ProjectIds.Contains(r.ProjectId));
        if (query.RouteIds.Length != 0) routes = routes.Where(r => query.RouteIds.Contains(r.Id));
        var items = new List<PortfolioRouteGeometry>();
        var project = after is null ? (Guid?)null : Guid.Parse(after.Text!);
        var previous = after?.Id ?? Guid.Empty;
        while (true)
        {
            var candidates = routes;
            if (project is Guid p)
                candidates = candidates.Where(r => r.ProjectId.CompareTo(p) > 0 ||
                    r.ProjectId == p && r.Id.CompareTo(previous) > 0);
            var batch = await candidates.OrderBy(r => r.ProjectId).ThenBy(r => r.Id).Take(32).ToArrayAsync(token);
            foreach (var row in batch)
            {
                var points = CrewTaskRouteResolver.ParseCenterline(row.Centerline);
                if (points is null ||
                    !viewport.Intersects(viewport.Factory.CreateLineString(points.Select(x => new Coordinate(x[0], x[1])).ToArray())))
                    continue;
                var route = await CrewTaskRouteResolver.ReadAsync(db, row.ProjectId, row.Id, token);
                if (route is null) continue;
                if (items.Count == query.Limit)
                    return new(items.ToArray(), new(0, scope.AsOf, 0, items[^1].RouteId, scope.AsOf, items[^1].ProjectId.ToString()));
                items.Add(new(row.ProjectId, row.Id, route.GeometryVersion, route.Centerline,
                    route.DisplaySections().Select(s => new RouteGeometrySection(s.SectionId, s.RoadSectionVersionId,
                        s.FromM, s.ToM, s.WidthM, s.WarrantyEndsAt)).ToArray(), route.SourceCurrent));
            }
            if (batch.Length < 32) return new(items.ToArray(), null);
            project = batch[^1].ProjectId;
            previous = batch[^1].Id;
        }
    }
}
