using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Surveys;

public sealed partial class DroneMissionRepository
{
    private static bool HasRouteProjection(MeasuredPoint[] points, int srid, decimal routeEnd)
    {
        if (points.Length < 2 || points[0].MeasureM != 0 || points[^1].MeasureM != routeEnd)
            return false;

        NetTopologySuite.Geometries.Coordinate? previous = null;
        foreach (var point in points)
        {
            var coordinate = Wgs84MetricProjection.Project((double)point.Longitude, (double)point.Latitude, srid);
            if (coordinate is null || previous?.Equals2D(coordinate) == true)
                return false;
            previous = coordinate;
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

                var reverse = sectionStrips[0].ReverseSection;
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
