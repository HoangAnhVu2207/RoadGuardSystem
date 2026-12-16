using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Projects;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Projects;

public sealed partial class ProjectRouteSetupRepository
{
    private sealed record SourceRead(ProjectRouteCandidate Candidate, ProjectRouteSource? Source);

    private static async Task<Dictionary<Guid, SourceRead>> ReadSourcesAsync(RoadGuardDbContext db, Guid project,
        int? srid, Guid[]? sectionIds, CancellationToken ct)
    {
        var roads = db.RoadSections.AsNoTracking().Where(section => section.ProjectId == project);
        if (sectionIds is not null) roads = roads.Where(section => sectionIds.Contains(section.Id));

        var sections = await (from section in roads
                              join version in db.RoadSectionVersions.AsNoTracking().Where(item => item.IsCurrent)
                                  on section.Id equals version.RoadSectionId into versions
                              from current in versions.DefaultIfEmpty()
                              join metadata in db.Set<RoadGeometryMetadata>().AsNoTracking()
                                  on current.Id equals metadata.RoadSectionVersionId into revisions
                              from confirmed in revisions.DefaultIfEmpty()
                              select new { section.Id, VersionId = (Guid?)current.Id, current.Geometry, confirmed.InputJson })
            .ToArrayAsync(ct);

        var versionIds = sections.Where(section => section.VersionId.HasValue).Select(section => section.VersionId!.Value).ToArray();
        var sets = await db.RoadSegmentSets.AsNoTracking()
            .Where(set => versionIds.Contains(set.RoadSectionVersionId) && set.Status == "PUBLISHED")
            .Select(set => new { set.Id, set.RoadSectionVersionId }).ToArrayAsync(ct);
        var setIds = sets.Select(set => set.Id).ToArray();
        var segments = await db.RoadSegments.AsNoTracking().Where(segment => setIds.Contains(segment.SegmentSetId))
            .OrderBy(segment => segment.Sequence)
            .Select(segment => new { segment.SegmentSetId, segment.RoadSectionVersionId, segment.FromOffsetMeters, segment.ToOffsetMeters })
            .ToArrayAsync(ct);
        var warranties = await db.Warranties.AsNoTracking()
            .Where(warranty => warranty.ProjectId == project &&
                               (warranty.Status == WarrantyStatus.Active || warranty.Status == WarrantyStatus.Planned))
            .Select(warranty => new { warranty.RoadSectionId, warranty.WarrantyEndDate })
            .ToArrayAsync(ct);
        var warrantyDates = warranties.ToLookup(warranty => warranty.RoadSectionId, warranty => warranty.WarrantyEndDate);
        var setsByVersion = sets.ToLookup(set => set.RoadSectionVersionId, set => set.Id);
        var segmentsBySet = segments.ToLookup(segment => segment.SegmentSetId);
        var result = new Dictionary<Guid, SourceRead>(sections.Length);

        foreach (var group in sections.GroupBy(section => section.Id))
        {
            var section = group.First();
            var warnings = new List<string>();
            Guid? version = group.Count() == 1 ? section.VersionId : null;
            var available = version.HasValue ? setsByVersion[version.Value].ToArray() : [];
            var set = available is [var single] ? (Guid?)single : null;
            var applicable = warrantyDates[section.Id].DefaultIfEmpty(warrantyDates[null].DefaultIfEmpty().Min()).Min();
            var warrantyEnds = applicable == default ? (DateTimeOffset?)null : WarrantyEnd(applicable);
            var input = ReadMetadata(section.InputJson);
            var vertices = input?.NativeAlignment is null ? MeasureVertices(section.Geometry, srid) : null;
            var length = vertices?[^1].Display.MeasureM;
            var widths = length.HasValue ? ReadWidths(input?.WidthProfile, length.Value) : null;

            if (version is null) warnings.Add("route_source_geometry_missing");
            if (set is null) warnings.Add("route_source_not_published");
            if (input is null) warnings.Add("route_source_width_missing");
            if (vertices is null) warnings.Add("route_source_projection_unavailable");
            if (length.HasValue && input is not null && widths is null) warnings.Add("route_source_width_invalid");
            if (warrantyEnds is null) warnings.Add("route_source_warranty_missing");

            if (set is Guid id && length.HasValue && !IsPublishedContinuous(
                segmentsBySet[id].Where(segment => segment.RoadSectionVersionId == version)
                    .Select(segment => (segment.FromOffsetMeters, segment.ToOffsetMeters)), length.Value))
                warnings.Add("route_source_offsets_invalid");

            var candidate = new ProjectRouteCandidate(section.Id, version, set, Position(vertices?[0]), Position(vertices?[^1]),
                length, widths ?? [], warrantyEnds, warnings.ToArray(), []);
            result.Add(section.Id, new(candidate, warnings.Count == 0
                ? new ProjectRouteSource(section.Id, version!.Value, set!.Value, vertices!, widths!, warrantyEnds!.Value)
                : null));
        }
        return result;
    }

    private static GeometryDraftInputFact? ReadMetadata(string? json)
    {
        if (json is null) return null;
        try { return JsonSerializer.Deserialize<GeometryDraftInputFact>(json); }
        catch (JsonException) { return null; }
    }

    private static ProjectRouteSourceVertex[]? MeasureVertices(LineString? geometry, int? srid)
    {
        if (geometry is null || srid is not (32648 or 32649) || geometry.SRID != srid || geometry.NumPoints < 2)
            return null;

        var vertices = new List<ProjectRouteSourceVertex>(geometry.NumPoints);
        Coordinate? previous = null;
        double measure = 0;
        foreach (var coordinate in geometry.Coordinates)
        {
            if (previous?.Equals2D(coordinate) == true) continue;
            var gps = Wgs84DisplayProjection.Coordinates(coordinate, srid.Value);
            if (gps is null) return null;
            if (previous is not null) measure += previous.Distance(coordinate);
            if (!ProjectRouteBuilder.TryMeasure(measure, out var rounded) ||
                vertices.Count > 0 && rounded <= vertices[^1].Display.MeasureM)
                return null;
            vertices.Add(new(coordinate.X, coordinate.Y, new(rounded, gps[0], gps[1])));
            previous = coordinate;
        }

        return vertices.Count >= 2 ? vertices.ToArray() : null;
    }

    private static ProjectRouteWidth[]? ReadWidths(WidthProfileItemFact[]? widths, decimal length)
    {
        if (widths is not { Length: > 0 }) return null;
        var intervals = new List<ProjectRouteWidth>(widths.Length);
        decimal expected = 0;
        foreach (var width in widths.OrderBy(item => item?.FromOffsetMeters))
        {
            if (width is null || !ProjectRouteBuilder.TryMeasure(width.FromOffsetMeters, out var from) ||
                !ProjectRouteBuilder.TryMeasure(width.ToOffsetMeters, out var to) ||
                !double.IsFinite(width.WidthMeters) || width.WidthMeters <= 0 || width.WidthMeters >= (double)decimal.MaxValue ||
                from != expected || to <= from || to > length)
                return null;
            intervals.Add(new(from, to, (decimal)width.WidthMeters));
            expected = to;
        }

        return expected == length ? intervals.ToArray() : null;
    }

    private static bool IsPublishedContinuous(IEnumerable<(double? From, double? To)> segments, decimal length)
    {
        decimal expected = 0;
        foreach (var segment in segments)
        {
            if (segment.From is not double start || segment.To is not double end ||
                !ProjectRouteBuilder.TryMeasure(start, out var from) || !ProjectRouteBuilder.TryMeasure(end, out var to) ||
                from != expected || to <= from || to > length)
                return false;
            expected = to;
        }

        return expected == length;
    }

    private static double[]? Position(ProjectRouteSourceVertex? vertex) =>
        vertex is not null ? [vertex.Display.Longitude, vertex.Display.Latitude] : null;

    // Warranties expressed as dates include the whole last calendar day in Vietnam.
    private static DateTimeOffset WarrantyEnd(DateOnly end)
    {
        if (end == DateOnly.MaxValue) return DateTimeOffset.MaxValue;
        return new DateTimeOffset(end.AddDays(1).ToDateTime(TimeOnly.MinValue), TimeSpan.FromHours(7)).ToUniversalTime();
    }
}
