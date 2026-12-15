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
    private sealed record Leg(Guid LegId, decimal FromM, decimal ToM);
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
