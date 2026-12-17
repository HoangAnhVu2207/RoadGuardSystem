namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;

public class MapViewportQuery : OperationsPageQuery
{
    public Guid[] ProjectIds { get; set; } = [];
    public string? Bbox { get; set; }
}
public sealed class DefectPinsQuery : MapViewportQuery
{
    public string? Status { get; set; }
}
public sealed class RouteGeometriesQuery : MapViewportQuery
{
    public Guid[] RouteIds { get; set; } = [];
}

public sealed record DefectPin(Guid ProjectId, Guid DefectId, string? DefectCode, double[] Coordinates);
public sealed record RouteGeometrySection(Guid SectionId, Guid RoadSectionVersionId, double FromM, double ToM,
    double WidthM, DateTimeOffset WarrantyEndsAt);
public sealed record PortfolioRouteGeometry(Guid ProjectId, Guid RouteId, string GeometryVersion,
    double[][] Centerline, RouteGeometrySection[] Sections, bool SourceCurrent);
