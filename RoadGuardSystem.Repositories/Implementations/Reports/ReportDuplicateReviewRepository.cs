using System.Data;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Reports;

namespace RoadGuardSystem.Repositories.Implementations.Reports;

public sealed class ReportDuplicateReviewRepository(
    RoadGuardDbContext db, IReportPossibleMatchesRepository matches, TimeProvider clock) : IReportDuplicateReviewRepository
{
    private const int MaxAttempts = 5;

    public Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token)
        => matches.ReadConsistentlyAsync(read, token);

    public Task<ReportDuplicateReviewRow[]> ListAsync(Guid project, int take, ReportDuplicateReviewPosition? after, CancellationToken token)
    {
        var beforeTime = after?.CreatedAt ?? DateTimeOffset.MaxValue;
        var beforeId = after?.SuggestionId ?? Guid.Empty;
        return db.Database.SqlQuery<ReportDuplicateReviewRow>($"""
            SELECT TOP ({take}) p.Id AS SuggestionId, p.SourceReportId, p.CandidateReportId,
                   p.SourceCaseId, p.CandidateCaseId, p.SourceEvidenceId, p.CandidateEvidenceId,
                   p.SourceReportVersion, p.CandidateReportVersion, sc.RowVersion AS SourceCaseVersion,
                   cc.RowVersion AS CandidateCaseVersion, p.DistanceMeters, p.TimeDeltaMilliseconds,
                   p.RadiusMeters, p.CandidateAccuracyMissing, p.AlgorithmVersion, p.CreatedAt
            FROM dbo.ReportDuplicateSuggestions AS p
            JOIN dbo.Reports AS sr ON sr.Id = p.SourceReportId AND sr.RowVersion = p.SourceReportVersion
            JOIN dbo.Reports AS cr ON cr.Id = p.CandidateReportId AND cr.RowVersion = p.CandidateReportVersion
            JOIN dbo.CaseReportLinks AS sl ON sl.ReportId = sr.Id AND sl.CaseId = p.SourceCaseId AND sl.EndedAt IS NULL
            JOIN dbo.CaseReportLinks AS cl ON cl.ReportId = cr.Id AND cl.CaseId = p.CandidateCaseId AND cl.EndedAt IS NULL
            JOIN dbo.IncidentCases AS sc ON sc.Id = sl.CaseId AND sc.ProjectId = p.ProjectId
            JOIN dbo.IncidentCases AS cc ON cc.Id = cl.CaseId AND cc.ProjectId = p.ProjectId
            WHERE p.ProjectId = {project} AND sc.Id <> cc.Id
              AND sc.Status IN ({(int)IncidentCaseStatus.Open}, {(int)IncidentCaseStatus.AwaitingEvidence})
              AND cc.Status IN ({(int)IncidentCaseStatus.Open}, {(int)IncidentCaseStatus.AwaitingEvidence})
              AND (p.CreatedAt < {beforeTime} OR (p.CreatedAt = {beforeTime} AND p.Id < {beforeId}))
              AND NOT EXISTS (
                  SELECT 1 FROM (VALUES (p.SourceReportId,p.SourceEvidenceId), (p.CandidateReportId,p.CandidateEvidenceId)) AS pin(ReportId, EvidenceId)
                  WHERE NOT EXISTS (
                      SELECT 1 FROM dbo.ReportOriginalEvidence AS e WHERE e.ReportId = pin.ReportId AND e.Id = pin.EvidenceId
                       AND e.VerificationState = {(int)EvidenceVerificationState.Verified}
                       AND e.CaptureMetadata_LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                       AND e.CaptureMetadata_Latitude BETWEEN -90 AND 90 AND e.CaptureMetadata_Longitude BETWEEN -180 AND 180
                      UNION ALL
                      SELECT 1 FROM dbo.ReportSupplementEvidence AS e WHERE e.ReportId = pin.ReportId AND e.Id = pin.EvidenceId
                       AND e.VerificationState = {(int)EvidenceVerificationState.Verified}
                       AND e.CaptureMetadata_LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                       AND e.CaptureMetadata_Latitude BETWEEN -90 AND 90 AND e.CaptureMetadata_Longitude BETWEEN -180 AND 180))
            ORDER BY p.CreatedAt DESC, p.Id DESC
            """).ToArrayAsync(token);
    }

    public Task<ReportDuplicateLease?> ClaimAsync(DateTimeOffset now, TimeSpan leaseDuration, CancellationToken token)
        => InWorkTransactionAsync<ReportDuplicateLease?>(IsolationLevel.ReadCommitted, async () =>
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE TOP (20) dbo.ReportDuplicateScanWork WITH (UPDLOCK,READPAST,READCOMMITTEDLOCK)
                SET LeaseToken = NULL, LeaseUntil = NULL, LastCode = 'scan_attempts_exhausted'
                WHERE CompletedGeneration < Generation AND Attempt >= {MaxAttempts} AND LeaseUntil <= {now}
                """, token);
            var rows = await db.Set<ReportDuplicateScanWork>().FromSqlInterpolated($"""
                SELECT TOP (1) * FROM dbo.ReportDuplicateScanWork WITH (UPDLOCK,READPAST,READCOMMITTEDLOCK)
                WHERE CompletedGeneration < Generation AND AvailableAt <= {now} AND Attempt < {MaxAttempts}
                  AND (LeaseUntil IS NULL OR LeaseUntil <= {now})
                ORDER BY AvailableAt, ProjectId, ReportId
                """).ToArrayAsync(token);
            if (rows.SingleOrDefault() is not { } work) return null;
            work.Attempt++;
            var leaseToken = Guid.NewGuid();
            work.LeaseToken = leaseToken;
            work.LeaseUntil = now + leaseDuration;
            await db.SaveChangesAsync(token);
            return new(work.ProjectId, work.ReportId, work.Generation, work.Attempt, leaseToken);
        }, token);

    public Task<bool> ScanAsync(ReportDuplicateLease lease, DateTimeOffset now, int radius, int limit, CancellationToken token)
        => InWorkTransactionAsync(IsolationLevel.Serializable, async () =>
        {
            // Read source before locking the job. Producers lock Case/Report before enqueueing.
            var source = await matches.GetReviewSourceAsync(lease.ProjectId, lease.ReportId, token);
            var rows = source is null ? [] : await matches.SearchAsync(lease.ProjectId, source, radius, limit, null, token, eligibleForLink: true);
            var locked = await db.Set<ReportDuplicateScanWork>().FromSqlInterpolated($"""
                SELECT * FROM dbo.ReportDuplicateScanWork WITH (UPDLOCK,HOLDLOCK)
                WHERE ProjectId = {lease.ProjectId} AND ReportId = {lease.ReportId}
                """).ToArrayAsync(token);
            var work = locked.SingleOrDefault();
            if (work is null || work.Generation != lease.Generation || work.LeaseToken != lease.Token ||
                work.LeaseUntil is not { } until || until <= clock.GetUtcNow())
                return false;

            if (source is not null)
            {
                var pairs = rows.Select(row =>
                {
                    var forward = source.ReportId.CompareTo(row.ReportId) < 0;
                    return (A: forward ? source.ReportId : row.ReportId, B: forward ? row.ReportId : source.ReportId, Row: row);
                });
                foreach (var pair in pairs.OrderBy(pair => pair.A).ThenBy(pair => pair.B))
                    await UpsertAsync(lease.ProjectId, pair.A, pair.B, source, pair.Row, radius, now, token);
            }

            work.CompletedGeneration = lease.Generation;
            work.LastCode = source is null ? "no_eligible_evidence" : null;
            work.LeaseToken = null;
            work.LeaseUntil = null;
            await db.SaveChangesAsync(token);
            return true;
        }, token);

    public async Task FailAsync(ReportDuplicateLease lease, DateTimeOffset now, CancellationToken token)
    {
        var retryAt = now.AddSeconds(5 * (1 << Math.Min(lease.Attempt - 1, 4)));
        var reason = lease.Attempt >= MaxAttempts ? "scan_attempts_exhausted" : "scan_retry";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.ReportDuplicateScanWork SET LeaseToken = NULL, LeaseUntil = NULL, AvailableAt = {retryAt}, LastCode = {reason}
            WHERE ProjectId = {lease.ProjectId} AND ReportId = {lease.ReportId} AND Generation = {lease.Generation}
              AND LeaseToken = {lease.Token}
            """, token);
    }

    private async Task UpsertAsync(Guid project, Guid left, Guid right, ReportMatchSource source, ReportMatchRow candidate,
        int radius, DateTimeOffset now, CancellationToken token)
    {
        var accuracyMissing = candidate.AccuracyMeters is not >= 0;
        var id = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.ReportDuplicateSuggestions WITH (UPDLOCK,HOLDLOCK)
            SET SourceReportId = {source.ReportId}, CandidateReportId = {candidate.ReportId},
                SourceCaseId = {source.CaseId}, CandidateCaseId = {candidate.CaseId},
                SourceEvidenceId = {source.EvidenceId}, CandidateEvidenceId = {candidate.EvidenceId},
                SourceReportVersion = {source.ReportVersion}, CandidateReportVersion = {candidate.ReportVersion},
                DistanceMeters = {candidate.DistanceMeters}, TimeDeltaMilliseconds = {candidate.TimeDeltaMilliseconds},
                RadiusMeters = {radius}, CandidateAccuracyMissing = {accuracyMissing}, AlgorithmVersion = {ReportDuplicateReview.Algorithm}
            WHERE ProjectId = {project} AND ReportAId = {left} AND ReportBId = {right};

            IF @@ROWCOUNT = 0
                INSERT INTO dbo.ReportDuplicateSuggestions
                    (Id, ProjectId, ReportAId, ReportBId, SourceReportId, CandidateReportId, SourceCaseId, CandidateCaseId,
                     SourceEvidenceId, CandidateEvidenceId, SourceReportVersion, CandidateReportVersion,
                     DistanceMeters, TimeDeltaMilliseconds, RadiusMeters, CandidateAccuracyMissing, AlgorithmVersion, CreatedAt)
                VALUES ({id}, {project}, {left}, {right}, {source.ReportId}, {candidate.ReportId}, {source.CaseId}, {candidate.CaseId},
                        {source.EvidenceId}, {candidate.EvidenceId}, {source.ReportVersion}, {candidate.ReportVersion},
                        {candidate.DistanceMeters}, {candidate.TimeDeltaMilliseconds}, {radius}, {accuracyMissing}, {ReportDuplicateReview.Algorithm}, {now});
            """, token);
    }

    private Task<T> InWorkTransactionAsync<T>(IsolationLevel isolation, Func<Task<T>> work, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(isolation, token);
            var value = await work();
            await transaction.CommitAsync(token);
            return value;
        });
}
