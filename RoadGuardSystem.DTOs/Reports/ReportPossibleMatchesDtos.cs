namespace RoadGuardSystem.DTOs.Reports;

public sealed record PossibleReportMatchSourceDto(Guid ReportId, Guid CaseId, Guid EvidenceId,
    DateTimeOffset SubmittedAt, decimal? Latitude, decimal? Longitude, decimal? AccuracyMeters, string[] ReasonCodes);

public sealed record PossibleReportMatchItemDto(Guid ReportId, Guid CaseId, Guid EvidenceId,
    DateTimeOffset SubmittedAt, decimal Latitude, decimal Longitude, decimal? AccuracyMeters,
    double DistanceMeters, double TimeDeltaSeconds, string Relationship, string[] ReasonCodes);

public sealed record PossibleReportMatchPageDto(PossibleReportMatchSourceDto Source, string LocationStatus,
    int RadiusMeters, string AlgorithmVersion, IReadOnlyList<PossibleReportMatchItemDto> Items, string? NextCursor);
