namespace RoadGuardSystem.Repositories.Reports;

public interface IReportDuplicateScanEnqueuer
{
    Task EnqueueAsync(Guid projectId, IEnumerable<Guid> reportIds, DateTimeOffset now, CancellationToken token);
}

public interface IReportDuplicateReviewRepository
{
    Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token);
    Task<ReportDuplicateReviewRow[]> ListAsync(Guid project, int take, ReportDuplicateReviewPosition? after, CancellationToken token);
    Task<ReportDuplicateLease?> ClaimAsync(DateTimeOffset now, TimeSpan leaseDuration, CancellationToken token);
    Task<bool> ScanAsync(ReportDuplicateLease lease, DateTimeOffset now, int radius, int limit, CancellationToken token);
    Task FailAsync(ReportDuplicateLease lease, DateTimeOffset now, CancellationToken token);
}

public sealed record ReportDuplicateLease(Guid ProjectId, Guid ReportId, long Generation, int Attempt, Guid Token);
public sealed record ReportDuplicateReviewPosition(DateTimeOffset CreatedAt, Guid SuggestionId);

public sealed class ReportDuplicateReviewRow
{
    public Guid SuggestionId { get; init; }
    public Guid SourceReportId { get; init; }
    public Guid CandidateReportId { get; init; }
    public Guid SourceCaseId { get; init; }
    public Guid CandidateCaseId { get; init; }
    public Guid SourceEvidenceId { get; init; }
    public Guid CandidateEvidenceId { get; init; }
    public byte[] SourceReportVersion { get; init; } = [];
    public byte[] CandidateReportVersion { get; init; } = [];
    public byte[] SourceCaseVersion { get; init; } = [];
    public byte[] CandidateCaseVersion { get; init; } = [];
    public double DistanceMeters { get; init; }
    public long TimeDeltaMilliseconds { get; init; }
    public int RadiusMeters { get; init; }
    public bool CandidateAccuracyMissing { get; init; }
    public string AlgorithmVersion { get; init; } = "";
    public DateTimeOffset CreatedAt { get; init; }
}
