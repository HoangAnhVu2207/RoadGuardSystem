namespace RoadGuardSystem.DTOs.Reports;

public sealed record ReportDuplicateReviewSideDto(Guid ReportId, Guid CaseId, Guid EvidenceId,
    string CaseVersion, string ReportVersion);
public sealed record ReportDuplicateReviewItemDto(Guid SuggestionId, ReportDuplicateReviewSideDto Source,
    ReportDuplicateReviewSideDto Candidate, double DistanceMeters, double TimeDeltaSeconds, int RadiusMeters,
    string[] ReasonCodes, string Relationship, string AlgorithmVersion, DateTimeOffset CreatedAt);
public sealed record ReportDuplicateReviewPageDto(IReadOnlyList<ReportDuplicateReviewItemDto> Items, string? NextCursor);
