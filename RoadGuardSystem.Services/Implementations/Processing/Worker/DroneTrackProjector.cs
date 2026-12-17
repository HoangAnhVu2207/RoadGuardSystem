using NetTopologySuite.Geometries;
using NetTopologySuite.Index.Strtree;
using RoadGuardSystem.BusinessObjects.Surveys;

namespace RoadGuardSystem.Services.Processing.Worker;

public readonly record struct DroneRouteVertex(decimal MeasureM, double X, double Y);
public readonly record struct DroneTrackSample(double X, double Y);

/// <summary>Configured metre limits for this evidence source and route, independent of the GPS timeline checks.</summary>
public sealed record DroneProjectionLimits(double MaxCrossTrackM, double MaxSampleDistanceM,
    decimal MaxMeasureStepM, double BranchAmbiguityM);

public static class DroneTrackProjector
{
    /// <summary>
    /// Projects consecutive samples in the same metric CRS as the connected, measured route.
    /// Each accepted span has consecutive samples and an unambiguous path on the pinned route.
    /// The caller validates clip and timeline eligibility first.
    /// </summary>
    public static IReadOnlyList<DroneInterval> Project(IReadOnlyList<DroneRouteVertex> route,
        IReadOnlyList<DroneTrackSample> track, DroneProjectionLimits limits)
    {
        var (_, spans) = ResolveTrack(route, track, limits);
        return DroneCoverage.Union(spans);
    }

    internal static (decimal?[] Measures, List<DroneInterval> Spans) ResolveTrack(IReadOnlyList<DroneRouteVertex> route,
        IReadOnlyList<DroneTrackSample> track, DroneProjectionLimits limits)
    {
        ValidateLimits(limits);
        var measures = new decimal?[track.Count];
        var edges = BuildRoute(route);
        var edgeIndex = new STRtree<int>();
        for (var index = 0; index < edges.Length; index++)
        {
            var edge = edges[index];
            edgeIndex.Insert(new Envelope(edge.Start.X, edge.End.X, edge.Start.Y, edge.End.Y), index);
        }

        var candidates = track.Select(point => FindProjections(point, route, edges, edgeIndex, limits)).ToArray();
        ProjectedSample? previous = null;
        var spans = new List<DroneInterval>();
        for (var index = 0; index < candidates.Length; index++)
        {
            var current = Resolve(candidates, index, route, limits);
            if (previous is { } first && current is { } second && Connected(first, second, route, limits))
                spans.Add(new(Math.Min(first.MeasureM, second.MeasureM), Math.Max(first.MeasureM, second.MeasureM)));
            measures[index] = current?.MeasureM;
            previous = current;
        }
        return (measures, spans);
    }

    private static void ValidateLimits(DroneProjectionLimits limits)
    {
        ArgumentNullException.ThrowIfNull(limits);
        if (!double.IsFinite(limits.MaxCrossTrackM) || limits.MaxCrossTrackM <= 0 ||
            !double.IsFinite(limits.MaxSampleDistanceM) || limits.MaxSampleDistanceM <= 0 ||
            limits.MaxMeasureStepM <= 0 ||
            !double.IsFinite(limits.BranchAmbiguityM) || limits.BranchAmbiguityM < 0)
            throw new ArgumentException("Positive drone projection limits and a finite branch margin are required.", nameof(limits));
    }

    private static MetricEdge[] BuildRoute(IReadOnlyList<DroneRouteVertex> route)
    {
        if (route.Count < 2 || route[0].MeasureM < 0)
            throw new ArgumentException("A measured route needs at least two vertices and nonnegative measures.", nameof(route));

        var edges = new MetricEdge[route.Count - 1];
        for (var index = 0; index < edges.Length; index++)
        {
            var from = route[index];
            var to = route[index + 1];
            var edge = new MetricEdge(new(from.X, from.Y), new(to.X, to.Y));
            if (!double.IsFinite(edge.LengthM) || edge.LengthM <= 0 || from.MeasureM >= to.MeasureM)
                throw new ArgumentException("Route edges need distinct finite coordinates and strictly increasing measures.", nameof(route));
            edges[index] = edge;
        }

        return edges;
    }

    private static ProjectedSample[] FindProjections(DroneTrackSample point, IReadOnlyList<DroneRouteVertex> route,
        MetricEdge[] edges, STRtree<int> edgeIndex, DroneProjectionLimits limits)
    {
        if (!double.IsFinite(point.X) || !double.IsFinite(point.Y)) return [];

        var search = new Envelope(point.X, point.X, point.Y, point.Y);
        search.ExpandBy(limits.MaxCrossTrackM);

        var candidates = new List<ProjectedSample>();
        foreach (var index in edgeIndex.Query(search))
        {
            var edge = edges[index];
            var ratio = Math.Clamp(edge.FractionAlong(point), 0d, 1d);
            if (!double.IsFinite(ratio)) continue;
            // A clamped vertex is a candidate only if the adjoining edge does not run closer to the sample.
            if (ratio == 0 && index > 0 && edges[index - 1].FractionAlong(point) < 1 ||
                ratio == 1 && index + 1 < edges.Length && edges[index + 1].FractionAlong(point) > 0)
                continue;

            var distance = edge.DistanceTo(point, ratio);
            if (!(distance <= limits.MaxCrossTrackM)) continue;
            var measure = route[index].MeasureM + (route[index + 1].MeasureM - route[index].MeasureM) * (decimal)ratio;
            candidates.Add(new(point, index, measure, distance));
        }

        if (candidates.Count == 0) return [];
        var closest = candidates.Min(candidate => candidate.DistanceM);
        return candidates.Where(candidate => candidate.DistanceM - closest <= limits.BranchAmbiguityM)
            .OrderBy(candidate => candidate.DistanceM)
            .ThenBy(candidate => candidate.EdgeIndex)
            .DistinctBy(candidate => candidate.MeasureM).ToArray();
    }

    private static ProjectedSample? Resolve(ProjectedSample[][] candidates, int index,
        IReadOnlyList<DroneRouteVertex> route, DroneProjectionLimits limits)
    {
        var current = candidates[index];
        if (current.Length == 1) return current[0];
        if (current.Length == 0 || index == 0 || index == candidates.Length - 1 ||
            candidates[index - 1].Length != 1 || candidates[index + 1].Length != 1)
            return null;

        // Resolve a crossing only with direct, unambiguous evidence on both sides.
        var left = candidates[index - 1][0];
        var right = candidates[index + 1][0];
        var connected = current.Where(candidate => Connected(left, candidate, route, limits) &&
            Connected(candidate, right, route, limits)).Take(2).ToArray();
        return connected.Length == 1 ? connected[0] : null;
    }

    private static bool Connected(ProjectedSample first, ProjectedSample second, IReadOnlyList<DroneRouteVertex> route,
        DroneProjectionLimits limits) =>
        first.MeasureM <= second.MeasureM ? IsContinuous(first, second, route, limits) : IsContinuous(second, first, route, limits);

    private static bool IsContinuous(ProjectedSample from, ProjectedSample to, IReadOnlyList<DroneRouteVertex> route,
        DroneProjectionLimits limits)
    {
        var measureStep = to.MeasureM - from.MeasureM;
        if (measureStep <= 0 || measureStep > limits.MaxMeasureStepM) return false;
        var chord = new MetricEdge(from.Point, to.Point);
        if (!(chord.LengthM > 0 && chord.LengthM <= limits.MaxSampleDistanceM)) return false;

        // Keep intermediate vertices within the sample chord's corridor and in the order the drone traversed them.
        var lastAlong = 0d;
        for (var index = from.EdgeIndex + 1; index <= to.EdgeIndex; index++)
        {
            var vertex = route[index];
            if (vertex.MeasureM <= from.MeasureM || vertex.MeasureM >= to.MeasureM) continue;
            var position = new DroneTrackSample(vertex.X, vertex.Y);
            var along = Math.Clamp(chord.FractionAlong(position), 0d, 1d);
            if (along < lastAlong || chord.DistanceTo(position, along) > limits.MaxCrossTrackM) return false;
            lastAlong = along;
        }

        return true;
    }

    private readonly record struct ProjectedSample(DroneTrackSample Point, int EdgeIndex, decimal MeasureM, double DistanceM);

    private readonly struct MetricEdge(DroneTrackSample start, DroneTrackSample end)
    {
        public DroneTrackSample Start { get; } = start;
        public DroneTrackSample End { get; } = end;
        public double LengthM { get; } = double.Hypot(end.X - start.X, end.Y - start.Y);

        public double FractionAlong(DroneTrackSample point)
        {
            if (point == Start) return 0;
            if (point == End) return 1;
            var unitX = (End.X - Start.X) / LengthM;
            var unitY = (End.Y - Start.Y) / LengthM;
            return ((point.X - Start.X) * unitX + (point.Y - Start.Y) * unitY) / LengthM;
        }

        public double DistanceTo(DroneTrackSample point, double ratio)
        {
            var x = Start.X + ratio * (End.X - Start.X);
            var y = Start.Y + ratio * (End.Y - Start.Y);
            return double.Hypot(point.X - x, point.Y - y);
        }
    }
}
