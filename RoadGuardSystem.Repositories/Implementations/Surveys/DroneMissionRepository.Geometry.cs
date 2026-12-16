using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private static bool IsMissionPosition(string position) => position is
        "LEFT_EDGE" or "LEFT_LANE" or "CENTER" or "RIGHT_LANE" or "RIGHT_EDGE";

    // Matches the profile exercised with embedded GPS on both curved Canal and Duong So 2
    // media. GPS qualifies longitudinal coverage only. PM still checks the visual position.
    private static readonly ProjectionLimits MissionPositionLimits = new(30, 35, 35, 0);

    private static void ValidatePositionLegs(Leg[] legs, decimal routeEnd)
    {
        var end = 0m;
        foreach (var group in legs.GroupBy(leg => (leg.FromM, leg.ToM)))
        {
            if (group.Key.FromM != end || group.Key.ToM - group.Key.FromM > 3000 ||
                group.Any(leg => !IsMissionPosition(leg.StripId)) ||
                group.Count() != group.Select(leg => leg.StripId).Distinct(StringComparer.Ordinal).Count())
                throw new DroneMissionException(422, "invalid_scope");
            end = group.Key.ToM;
        }
        if (end != routeEnd)
            throw new DroneMissionException(422, "invalid_scope");
    }

    private async Task<(MeasuredPoint[], ProjectionLimits?, DroneRouteStrip[])> LegacyProjection(Guid project,
        CrewTaskRouteSnapshot route, CancellationToken ct)
    {
        var strips = await ReadStripsAsync(db, project, route.RouteId, route.GeometryVersion, ct);
        var points = await db.Database.SqlQuery<MeasuredPoint>($"""
            SELECT MeasureM, Longitude, Latitude FROM dbo.DroneRouteMeasurePoints
            WHERE ProjectId={project} AND RouteId={route.RouteId} AND GeometryVersion={route.GeometryVersion}
            """).OrderBy(p => p.MeasureM).ToArrayAsync(ct);
        var limits = await db.Database.SqlQuery<ProjectionLimits>($"""
            SELECT MaxCrossTrackM, MaxSampleDistanceM, MaxMeasureStepM, BranchAmbiguityM FROM dbo.DroneRouteProjectionProfiles
            WHERE ProjectId={project} AND RouteId={route.RouteId} AND GeometryVersion={route.GeometryVersion}
            """).SingleOrDefaultAsync(ct);
        return (points, limits, strips);
    }

    private async Task<(MeasuredPoint[], ProjectionLimits?, DroneRouteStrip[])> MissionPositionProjection(
        CrewTaskRouteSnapshot route, Leg[] legs, int? srid, CancellationToken ct)
    {
        if (srid is not int metricSrid || route.EngineeringUtmSrid is int pinnedSrid && pinnedSrid != metricSrid)
            throw new DroneMissionException(422, "route_projection_unavailable");

        var strips = new List<DroneRouteStrip>();
        var measured = new List<MeasuredPoint>();
        var cursor = 0;
        foreach (var section in route.Sections)
        {
            var from = (decimal)section.FromM;
            var to = (decimal)section.ToM;
            var reverse = section.ReverseSection ?? await ReadLegacySection(route, section, metricSrid, measured,
                cursor, ct);
            if (section.ReverseSection is null)
                cursor = measured.Count - 1;

            foreach (var leg in legs)
            {
                var lower = Math.Max(from, leg.FromM);
                var upper = Math.Min(to, leg.ToM);
                if (lower < upper)
                    strips.Add(new(section.SectionId, leg.StripId, lower, upper, reverse));
            }
        }
        if (route.MeasuredVertices is { } vertices)
            return (vertices.Select(point =>
                    new MeasuredPoint(point.MeasureM, (decimal)point.Longitude, (decimal)point.Latitude)).ToArray(),
                MissionPositionLimits, strips.ToArray());

        if (measured.Count != route.Centerline.Length)
            throw new DroneMissionException(422, "route_projection_unavailable");
        return (measured.ToArray(), MissionPositionLimits, strips.ToArray());
    }

    private async Task<bool> ReadLegacySection(CrewTaskRouteSnapshot route, CrewTaskRouteSectionSnapshot section,
        int srid, List<MeasuredPoint> measured, int cursor, CancellationToken ct)
    {
        // An old mapping has no pinned direction. Require its entire stored centerline to
        // match the authoritative source vertices in sequence before accepting either direction.
        var line = await db.RoadSectionVersions.Where(version => version.Id == section.RoadSectionVersionId)
            .Select(version => version.Geometry).SingleAsync(ct);
        if (line.SRID != srid)
            throw new DroneMissionException(422, "route_projection_unavailable");
        var coordinates = line.Coordinates.Where((point, index) => index == 0 ||
            !point.Equals2D(line.GetCoordinateN(index - 1))).ToArray();
        if (coordinates.Length < 2 || coordinates.Length > route.Centerline.Length - cursor)
            throw new DroneMissionException(422, "route_projection_unavailable");
        var display = coordinates.Select(point => Wgs84DisplayProjection.Coordinates(point, srid)).ToArray();
        var slice = route.Centerline.AsSpan(cursor, display.Length).ToArray();
        static bool SamePosition(double[]? first, double[] second) => first is { Length: 2 } &&
            Math.Round(first[0], 7) == Math.Round(second[0], 7) && Math.Round(first[1], 7) == Math.Round(second[1], 7);

        var forward = display.Zip(slice, SamePosition).All(match => match);
        var backwards = display.Reverse().Zip(slice, SamePosition).All(match => match);
        if (forward == backwards)
            throw new DroneMissionException(422, "route_projection_unavailable");
        if (backwards)
            Array.Reverse(coordinates);

        var from = (decimal)section.FromM;
        var to = (decimal)section.ToM;
        var traveled = 0d;
        var length = line.Length;
        if (!double.IsFinite(length) || length <= 0)
            throw new DroneMissionException(422, "route_projection_unavailable");
        if (cursor == 0)
            measured.Add(new(from, (decimal)slice[0][0], (decimal)slice[0][1]));
        for (var index = 1; index < coordinates.Length; index++)
        {
            traveled += coordinates[index - 1].Distance(coordinates[index]);
            var measure = index == coordinates.Length - 1 ? to : from + (to - from) * (decimal)(traveled / length);
            measured.Add(new(measure, (decimal)slice[index][0], (decimal)slice[index][1]));
        }
        return backwards;
    }

    private static bool HasRouteProjection(MeasuredPoint[] points, int srid, decimal routeEnd)
    {
        if (points.Length < 2 || points[0].MeasureM != 0 || points[^1].MeasureM != routeEnd)
            return false;

        Coordinate? previous = null;
        var lastMeasure = -1m;
        foreach (var point in points)
        {
            var coordinate = Wgs84MetricProjection.Project((double)point.Longitude, (double)point.Latitude, srid);
            if (coordinate is null || previous?.Equals2D(coordinate) == true || point.MeasureM <= lastMeasure)
                return false;
            previous = coordinate;
            lastMeasure = point.MeasureM;
        }

        return true;
    }

    private async Task<DroneRequiredCell[]> Cells(CrewTaskRouteSnapshot route, DroneRouteStrip[] strips, CancellationToken token)
    {
        if (strips.Any(strip => !route.Sections.Any(section => section.SectionId == strip.SectionId)))
            throw new DroneMissionException(422, "invalid_scope");

        var cells = new List<DroneRequiredCell>();
        foreach (var section in route.Sections)
        {
            var start = (decimal)section.FromM;
            var end = (decimal)section.ToM;
            var sectionStrips = strips.Where(strip => strip.SectionId == section.SectionId).ToArray();
            if (sectionStrips.Length == 0 || sectionStrips.Any(strip => strip.FromM < start || strip.ToM > end ||
                strip.ReverseSection != sectionStrips[0].ReverseSection))
                throw new DroneMissionException(422, "invalid_scope");

            var sets = await db.RoadSegmentSets.Where(set => set.RoadSectionVersionId == section.RoadSectionVersionId &&
                set.Status == "PUBLISHED").Select(set => set.Id).Take(2).ToArrayAsync(token);
            if (sets.Length != 1) throw new DroneMissionException(422, "invalid_scope");
            if (section.SegmentSetId is Guid pinnedSet && sets[0] != pinnedSet)
                throw new DroneMissionException(409, "geometry_changed");

            var segments = await db.RoadSegments.Where(segment => segment.SegmentSetId == sets[0] &&
                segment.RoadSectionVersionId == section.RoadSectionVersionId)
                .OrderBy(segment => segment.FromOffsetMeters)
                .Select(segment => new { segment.Id, segment.FromOffsetMeters, segment.ToOffsetMeters })
                .ToArrayAsync(token);
            var offset = 0m;
            foreach (var segment in segments)
            {
                if (segment.FromOffsetMeters is not double storedFrom || segment.ToOffsetMeters is not double storedTo ||
                    !double.IsFinite(storedFrom) || !double.IsFinite(storedTo))
                    throw new DroneMissionException(422, "invalid_scope");

                // Match the three-decimal chainage used by the flight plan and track result.
                var from = decimal.Round((decimal)storedFrom, 3);
                var to = decimal.Round((decimal)storedTo, 3);
                if (from != offset || to <= from || to > end - start)
                    throw new DroneMissionException(422, "invalid_scope");
                offset = to;

                var reverse = section.ReverseSection ?? sectionStrips[0].ReverseSection;
                var segmentStart = reverse ? end - to : start + from;
                var segmentEnd = reverse ? end - from : start + to;
                foreach (var strip in sectionStrips)
                {
                    var lower = Math.Max(segmentStart, strip.FromM);
                    var upper = Math.Min(segmentEnd, strip.ToM);
                    if (upper > lower)
                        cells.Add(new(section.SectionId, section.RoadSectionVersionId, segment.Id, strip.StripId, new(lower, upper)));
                }
            }
            if (offset != end - start) throw new DroneMissionException(422, "invalid_scope");
        }
        return cells.ToArray();
    }
}
