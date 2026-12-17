using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Services.Processing.Worker;

internal static class DroneClipTrack
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly DroneClipGpsResult InvalidProfile = new("SYSTEM_ERROR", "ROUTE_PROJECTION_UNAVAILABLE", []);
    private sealed record Point(decimal MeasureM, double Longitude, double Latitude);
    private sealed record Leg(Guid LegId, decimal FromM, decimal ToM, string? StripId);
    private sealed record Assignment(Leg[] Legs, DroneRequiredCell[] Cells);

    // A cue locates the aircraft within the flight plan. It is never the defect's ground point.
    internal static Func<int, DroneRequiredCell?> ResolveFrames(RoadGuardSystem.Repositories.Processing.DroneAiPin pin,
        IReadOnlyList<AiDroneInterval> samples)
    {
        var snapshot = JsonSerializer.Deserialize<Snapshot>(pin.Snapshot, Json)!;
        var assignment = JsonSerializer.Deserialize<Assignment>(pin.Snapshot, Json)!;
        var leg = assignment.Legs.Single(l => l.LegId == pin.LegId);
        var flown = JsonSerializer.Deserialize<DroneInterval[]>(pin.Flown, Json)!;
        var srid = snapshot.ProjectionSrid!.Value;
        var vertices = snapshot.MeasurePoints!.Select(p =>
        {
            var point = Wgs84MetricProjection.Project(p.Longitude, p.Latitude, srid)
                ?? throw new InvalidDataException("DRONE_ROUTE_INVALID");
            return new DroneRouteVertex(p.MeasureM, point.X, point.Y);
        }).ToArray();
        var track = samples.Select(sample =>
            Wgs84MetricProjection.Project((double)sample.Longitude, (double)sample.Latitude, srid) is { } coordinate
                ? new DroneTrackSample(coordinate.X, coordinate.Y)
                : new DroneTrackSample(double.NaN, double.NaN)).ToArray();
        var (measures, _) = DroneTrackProjector.ResolveTrack(vertices, track, snapshot.ProjectionLimits!);
        var starts = samples.Select(s => s.StartMs).ToArray();
        return timestamp =>
        {
            var index = Array.BinarySearch(starts, (long)timestamp);
            if (index < 0) index = ~index - 1;
            if (index < 0 || timestamp >= samples[index].EndMs || measures[index] is not decimal m ||
                m < leg.FromM || m >= leg.ToM || !flown.Any(span => span.FromM <= m && m <= span.ToM))
                return null;
            return assignment.Cells.SingleOrDefault(c => c.StripId == leg.StripId && c.Range.FromM <= m && m < c.Range.ToM);
        };
    }
    private sealed record Snapshot(Point[]? MeasurePoints, int? ProjectionSrid, DroneProjectionLimits? ProjectionLimits, Leg[]? Legs);

    public static DroneClipGpsResult Project(string snapshotJson, Guid legId, IReadOnlyList<AiDroneInterval> samples)
    {
        try
        {
            var snapshot = JsonSerializer.Deserialize<Snapshot>(snapshotJson, Json);
            if (snapshot is not { ProjectionSrid: int srid, ProjectionLimits: { } limits, MeasurePoints: { Length: >= 2 } points })
                return InvalidProfile;

            var leg = snapshot.Legs?.SingleOrDefault(leg => leg?.LegId == legId);
            if (leg is null || leg.FromM < 0 || leg.ToM <= leg.FromM)
                return InvalidProfile;

            var vertices = new List<DroneRouteVertex>(points.Length);
            foreach (var point in points)
            {
                if (point is null || Wgs84MetricProjection.Project(point.Longitude, point.Latitude, srid) is not { } coordinate)
                    return InvalidProfile;
                vertices.Add(new(point.MeasureM, coordinate.X, coordinate.Y));
            }
            if (vertices[0].MeasureM > leg.FromM || vertices[^1].MeasureM < leg.ToM)
                return InvalidProfile;

            var track = samples.Select(sample =>
                Wgs84MetricProjection.Project((double)sample.Longitude, (double)sample.Latitude, srid) is { } coordinate
                    ? new DroneTrackSample(coordinate.X, coordinate.Y)
                    : new DroneTrackSample(double.NaN, double.NaN)).ToArray();
            var flown = DroneTrackProjector.Project(vertices, track, limits)
                .Select(interval =>
                {
                    var from = Math.Max(interval.FromM, leg.FromM);
                    var to = Math.Min(interval.ToM, leg.ToM);
                    // Persist only full millimetres justified by the measured interval.
                    return new DroneInterval(
                        decimal.Ceiling(from * 1000m) / 1000m, decimal.Floor(to * 1000m) / 1000m);
                })
                .Where(interval => interval.FromM < interval.ToM).ToArray();
            return flown.Length == 0
                ? new("SUPPLEMENT_REQUIRED", "GPS_OFF_ASSIGNED_LEG", [])
                : new("PASSED", null, flown);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or ArgumentException or OverflowException)
        {
            return InvalidProfile;
        }
    }
}
