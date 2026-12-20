namespace RoadGuardSystem.BusinessObjects.Reports;

public static class ReportDuplicateReview
{
    public const string FeatureKey = "Features:ReportDuplicateReviewEnabled";
    public const string Algorithm = "report-match-v1";
}

public sealed class ReportDuplicateScanWork
{
    public Guid ProjectId { get; set; }
    public Guid ReportId { get; set; }
    public long Generation { get; set; }
    public long CompletedGeneration { get; set; }
    public DateTimeOffset AvailableAt { get; set; }
    public int Attempt { get; set; }
    public Guid? LeaseToken { get; set; }
    public DateTimeOffset? LeaseUntil { get; set; }
    public string? LastCode { get; set; }
}

public sealed class ReportDuplicateSuggestion
{
    public Guid Id { get; set; }
    public Guid ProjectId { get; set; }
    public Guid ReportAId { get; set; }
    public Guid ReportBId { get; set; }
    public Guid SourceReportId { get; set; }
    public Guid CandidateReportId { get; set; }
    public Guid SourceCaseId { get; set; }
    public Guid CandidateCaseId { get; set; }
    public Guid SourceEvidenceId { get; set; }
    public Guid CandidateEvidenceId { get; set; }
    public byte[] SourceReportVersion { get; set; } = [];
    public byte[] CandidateReportVersion { get; set; } = [];
    public double DistanceMeters { get; set; }
    public long TimeDeltaMilliseconds { get; set; }
    public int RadiusMeters { get; set; }
    public bool CandidateAccuracyMissing { get; set; }
    public string AlgorithmVersion { get; set; } = ReportDuplicateReview.Algorithm;
    public DateTimeOffset CreatedAt { get; set; }
}
