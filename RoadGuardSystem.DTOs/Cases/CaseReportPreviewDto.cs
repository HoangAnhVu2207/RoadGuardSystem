namespace RoadGuardSystem.DTOs.Cases;

public sealed record CaseReportPreviewDto(string ContentUrl, DateTime ExpiresAt, string MediaType);
