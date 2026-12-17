using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Defects;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PointSourceDecisionDto(string? Action, Guid[]? SourceIds,
    [property: JsonRequired] Guid? TargetDefectId, string? Reason, Guid[]? EvidenceFileIds, PointClassificationDto? Classification);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PointClassificationDto(string? DefectTypeCode, string? Severity);
public sealed record PointDecisionResultDto(Guid DefectId, Guid[] AffectedReportIds, string Version);
public sealed record RouteDefectPageDto(RouteDefectDto[] Items, string Version, string? NextCursor);
public sealed record RouteDefectDto(Guid DefectId, string Code, RoutePointDto? Point, Guid[] PhotoFileIds,
    Guid[] SourceIds, string State, string Version, string Severity, ProjectEvidenceReferenceDto[] EvidenceRefs,
    Guid? AcceptedPackageId = null, Guid? PreviousDefectId = null, Guid? PriorPackageId = null, Guid? PriorAttemptId = null,
    bool CanAssignMeasurement = false, string? MeasurementBlockReason = null);
public sealed record ProjectEvidenceReferenceDto(Guid SourceId, Guid FileId);
public sealed record RoutePointDto(decimal Latitude, decimal Longitude, decimal? AccuracyMeters);
public sealed record RouteDensityDto(int DistinctCount, DensityPointDto[] Points, string GeometryVersion);
public sealed record DensityPointDto(Guid DefectId, RoutePointDto? Point, int Weight, string Severity);
public sealed record ProjectPreviewDto(string ContentUrl, DateTime ExpiresAt, string MediaType);
