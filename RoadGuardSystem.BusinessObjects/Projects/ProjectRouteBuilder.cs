using NetTopologySuite.Geometries;

namespace RoadGuardSystem.BusinessObjects.Projects;

public sealed record ProjectRouteSelection(Guid RoadSectionId, Guid RoadSectionVersionId, Guid SegmentSetId, bool ReverseSection);
public sealed record ProjectRouteVertex(decimal MeasureM, double Longitude, double Latitude);
public sealed record ProjectRouteSourceVertex(double X, double Y, ProjectRouteVertex Display);
public sealed record ProjectRouteWidth(decimal FromM, decimal ToM, decimal WidthM);
public sealed record ProjectRouteSource(Guid RoadSectionId, Guid RoadSectionVersionId, Guid SegmentSetId,
    ProjectRouteSourceVertex[] Vertices, ProjectRouteWidth[] Widths, DateTimeOffset WarrantyEndsAt);
public sealed record ProjectRouteSection(ProjectRouteSource Source, bool ReverseSection, decimal FromM, decimal ToM,
    ProjectRouteWidth[] Widths);
public sealed record ProjectRouteLayout(ProjectRouteSection[] Sections, ProjectRouteVertex[] Vertices)
{
    public DateTimeOffset WarrantyEndsAt => Sections.Max(section => section.Source.WarrantyEndsAt);
}

public static class ProjectRouteBuilder
{
    public static ProjectRouteLayout? Build(
        IReadOnlyList<(ProjectRouteSource Source, bool Reverse)> selected, out int invalidOrdinal)
    {
        invalidOrdinal = 0;
        if (selected.Count == 0) return null;

        var sections = new List<ProjectRouteSection>(selected.Count);
        var vertices = new List<ProjectRouteVertex>();
        var metric = new List<Coordinate>();
        var seen = new HashSet<Guid>();
        decimal from = 0;
        (double X, double Y)? previous = null;
        for (var i = 0; i < selected.Count; i++)
        {
            invalidOrdinal = i;
            var (source, reverse) = selected[i];
            if (!seen.Add(source.RoadSectionId) || !IsUsableSource(source)) return null;

            var oriented = reverse ? source.Vertices.Reverse() : source.Vertices;
            var length = source.Vertices[^1].Display.MeasureM;
            var beginning = true;
            foreach (var vertex in oriented)
            {
                var location = (vertex.X, vertex.Y);
                if (beginning && previous is { } end && end != location) return null;
                if (previous != location)
                {
                    var measure = from + (reverse ? length - vertex.Display.MeasureM : vertex.Display.MeasureM);
                    if (vertices.Count > 0 && measure <= vertices[^1].MeasureM) return null;
                    vertices.Add(vertex.Display with { MeasureM = measure });
                    metric.Add(new(vertex.X, vertex.Y));
                }
                beginning = false;
                previous = location;
            }

            var widths = (reverse ? source.Widths.Reverse() : source.Widths)
                .Select(width => reverse
                    ? new ProjectRouteWidth(from + length - width.ToM, from + length - width.FromM, width.WidthM)
                    : new ProjectRouteWidth(from + width.FromM, from + width.ToM, width.WidthM)).ToArray();
            sections.Add(new(source, reverse, from, from + length, widths));
            from += length;
        }

        // Intersecting interiors have more than one station at the same position.
        if (metric.Count < 2 || !new GeometryFactory().CreateLineString(metric.ToArray()).IsSimple ||
            metric[0].Equals2D(metric[^1])) return null;
        return new(sections.ToArray(), vertices.ToArray());
    }

    public static ProjectRouteLayout? FindUniqueFullPath(IReadOnlyList<ProjectRouteSource> sources)
    {
        if (sources.Count == 0) return null;
        if (sources.Count == 1) return Build([(sources[0], false)], out _);

        var endpoints = new Dictionary<(double X, double Y), List<(ProjectRouteSource Source, bool Reverse)>>();
        foreach (var source in sources)
        {
            if (source.Vertices.Length < 2) return null;
            var first = Endpoint(source.Vertices[0]);
            var last = Endpoint(source.Vertices[^1]);
            if (first == last) return null;
            Add(first, (source, false));
            Add(last, (source, true));
        }

        if (endpoints.Values.Any(edges => edges.Count > 2)) return null;
        var ends = endpoints.Where(item => item.Value.Count == 1).Select(item => item.Key).Order().ToArray();
        if (ends.Length != 2) return null;

        var ordered = new List<(ProjectRouteSource Source, bool Reverse)>(sources.Count);
        var at = ends[0];
        var seen = new HashSet<Guid>();
        while (true)
        {
            var next = endpoints[at].FirstOrDefault(edge => !seen.Contains(edge.Source.RoadSectionId));
            if (next.Source is null) break;

            ordered.Add(next);
            seen.Add(next.Source.RoadSectionId);
            at = Endpoint(next.Source.Vertices[next.Reverse ? 0 : ^1]);
        }
        return ordered.Count == sources.Count ? Build(ordered, out _) : null;

        void Add((double X, double Y) endpoint, (ProjectRouteSource Source, bool Reverse) edge)
        {
            if (!endpoints.TryGetValue(endpoint, out var edges)) endpoints.Add(endpoint, edges = []);
            edges.Add(edge);
        }
    }

    private static bool IsUsableSource(ProjectRouteSource source)
    {
        if (source.Vertices.Length < 2 || source.Vertices[0].Display.MeasureM != 0) return false;
        decimal previous = -1;
        foreach (var vertex in source.Vertices)
        {
            if (!double.IsFinite(vertex.X) || !double.IsFinite(vertex.Y) ||
                !double.IsFinite(vertex.Display.Longitude) || vertex.Display.Longitude is < -180 or > 180 ||
                !double.IsFinite(vertex.Display.Latitude) || vertex.Display.Latitude is < -90 or > 90 ||
                vertex.Display.MeasureM <= previous)
                return false;
            previous = vertex.Display.MeasureM;
        }

        decimal next = 0;
        foreach (var width in source.Widths)
        {
            if (width.FromM != next || width.ToM <= width.FromM || width.WidthM <= 0) return false;
            next = width.ToM;
        }
        return next == previous;
    }

    public static bool TryMeasure(double value, out decimal measure)
    {
        measure = 0;
        if (!double.IsFinite(value) || value < 0 || value >= (double)decimal.MaxValue) return false;
        measure = decimal.Round((decimal)value, 3);
        return true;
    }

    private static (double X, double Y) Endpoint(ProjectRouteSourceVertex vertex) => (vertex.X, vertex.Y);
}
