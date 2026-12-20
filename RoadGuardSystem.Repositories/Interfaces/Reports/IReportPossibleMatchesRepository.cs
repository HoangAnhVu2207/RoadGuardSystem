namespace RoadGuardSystem.Repositories.Reports;

public interface IReportPossibleMatchesRepository
{
    Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token);
    Task<ReportMatchSource?> GetSourceAsync(Guid projectId, Guid reportId, Guid evidenceId, CancellationToken token);
    Task<ReportMatchSource?> GetReviewSourceAsync(Guid projectId, Guid reportId, CancellationToken token);
    Task<ReportMatchRow[]> SearchAsync(Guid projectId, ReportMatchSource source, int radiusMeters,
        int take, ReportMatchPosition? after, CancellationToken token, bool eligibleForLink = false);
}

public sealed record ReportMatchSource(Guid ReportId, Guid CaseId, Guid EvidenceId, DateTimeOffset SubmittedAt,
    decimal? Latitude, decimal? Longitude, decimal? AccuracyMeters, byte[] ReportVersion, byte[] CaseVersion);

public sealed record ReportMatchRow(Guid ReportId, Guid CaseId, Guid EvidenceId, DateTimeOffset SubmittedAt,
    decimal Latitude, decimal Longitude, decimal? AccuracyMeters, double DistanceMeters, long TimeDeltaMilliseconds, byte[] ReportVersion);

public sealed record ReportMatchPosition(double DistanceMeters, long TimeDeltaMilliseconds, Guid ReportId);
