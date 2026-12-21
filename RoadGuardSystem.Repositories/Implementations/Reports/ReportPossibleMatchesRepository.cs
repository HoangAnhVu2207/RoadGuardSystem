using System.Data;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.Repositories.Reports;

namespace RoadGuardSystem.Repositories.Implementations.Reports;

public sealed class ReportPossibleMatchesRepository(RoadGuardDbContext db) : IReportPossibleMatchesRepository
{
    public Task<T> ReadConsistentlyAsync<T>(Func<CancellationToken, Task<T>> read, CancellationToken token)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
            var result = await read(token);
            await transaction.CommitAsync(token);
            return result;
        });

    public Task<ReportMatchSource?> GetSourceAsync(Guid projectId, Guid reportId, Guid evidenceId, CancellationToken token)
        => GetSourceCoreAsync(projectId, reportId, evidenceId, token);

    public Task<ReportMatchSource?> GetReviewSourceAsync(Guid projectId, Guid reportId, CancellationToken token)
        => GetSourceCoreAsync(projectId, reportId, null, token);

    private Task<ReportMatchSource?> GetSourceCoreAsync(Guid projectId, Guid reportId, Guid? evidenceId, CancellationToken token)
        => db.Database.SqlQuery<ReportMatchSource>($"""
            SELECT TOP (1) report.Id AS ReportId, incident.Id AS CaseId, evidence.Id AS EvidenceId,
                   report.ReceivedAt AS SubmittedAt,
                   CASE WHEN evidence.LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                       THEN evidence.Latitude END AS Latitude,
                   CASE WHEN evidence.LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                       THEN evidence.Longitude END AS Longitude,
                   CASE WHEN evidence.LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                       THEN evidence.AccuracyMeters END AS AccuracyMeters,
                   report.RowVersion AS ReportVersion, incident.RowVersion AS CaseVersion
            FROM dbo.Reports AS report
            JOIN dbo.CaseReportLinks AS link ON link.ReportId = report.Id AND link.EndedAt IS NULL
            JOIN dbo.IncidentCases AS incident ON incident.Id = link.CaseId AND incident.ProjectId = {projectId}
            CROSS APPLY (
                SELECT Id, CAST(0 AS bit) AS IsSupplement, CaptureMetadata_LocationSource AS LocationSource,
                       CaptureMetadata_Latitude AS Latitude, CaptureMetadata_Longitude AS Longitude,
                       CaptureMetadata_AccuracyMeters AS AccuracyMeters
                FROM dbo.ReportOriginalEvidence
                WHERE ReportId = report.Id AND ({evidenceId} IS NULL OR Id = {evidenceId}) AND VerificationState = {(int)EvidenceVerificationState.Verified}
                UNION ALL
                SELECT Id, CAST(1 AS bit), CaptureMetadata_LocationSource, CaptureMetadata_Latitude, CaptureMetadata_Longitude,
                       CaptureMetadata_AccuracyMeters
                FROM dbo.ReportSupplementEvidence
                WHERE ReportId = report.Id AND ({evidenceId} IS NULL OR Id = {evidenceId}) AND VerificationState = {(int)EvidenceVerificationState.Verified}
            ) AS evidence
            WHERE report.Id = {reportId}
              AND ({evidenceId} IS NOT NULL OR (
                   incident.Status IN ({(int)IncidentCaseStatus.Open}, {(int)IncidentCaseStatus.AwaitingEvidence})
                   AND evidence.LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                   AND evidence.Latitude BETWEEN -90 AND 90 AND evidence.Longitude BETWEEN -180 AND 180))
            ORDER BY evidence.IsSupplement, evidence.Id
            """).SingleOrDefaultAsync(token);

    public Task<ReportMatchRow[]> SearchAsync(Guid projectId, ReportMatchSource source, int radiusMeters,
        int take, ReportMatchPosition? after, CancellationToken token, bool eligibleForLink = false)
    {
        var afterDistance = after?.DistanceMeters ?? -1;
        var afterTime = after?.TimeDeltaMilliseconds ?? -1;
        var afterReport = after?.ReportId ?? Guid.Empty;
        var latitude = (double)source.Latitude!.Value;
        var longitude = (double)source.Longitude!.Value;
        return db.Database.SqlQuery<ReportMatchRow>($"""
            SELECT TOP ({take}) ranked.ReportId, ranked.CaseId, ranked.EvidenceId, ranked.SubmittedAt,
                   ranked.Latitude, ranked.Longitude, ranked.AccuracyMeters, ranked.DistanceMeters,
                   ranked.TimeDeltaMilliseconds, ranked.ReportVersion
            FROM (
                SELECT report.Id AS ReportId, incident.Id AS CaseId, evidence.Id AS EvidenceId,
                       report.ReceivedAt AS SubmittedAt, evidence.Latitude, evidence.Longitude, evidence.AccuracyMeters,
                       measured.DistanceMeters, report.RowVersion AS ReportVersion,
                       ABS(DATEDIFF_BIG(millisecond, {source.SubmittedAt}, report.ReceivedAt)) AS TimeDeltaMilliseconds,
                       ROW_NUMBER() OVER (PARTITION BY report.Id ORDER BY measured.DistanceMeters, evidence.Id) AS EvidenceRank
                FROM dbo.Reports AS report
                JOIN dbo.CaseReportLinks AS link ON link.ReportId = report.Id AND link.EndedAt IS NULL
                JOIN dbo.IncidentCases AS incident ON incident.Id = link.CaseId AND incident.ProjectId = {projectId}
                CROSS APPLY (
                    SELECT Id, CaptureMetadata_Latitude AS Latitude, CaptureMetadata_Longitude AS Longitude,
                           CaptureMetadata_AccuracyMeters AS AccuracyMeters
                    FROM dbo.ReportOriginalEvidence
                    WHERE ReportId = report.Id AND VerificationState = {(int)EvidenceVerificationState.Verified}
                        AND CaptureMetadata_LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                    UNION ALL
                    SELECT Id, CaptureMetadata_Latitude, CaptureMetadata_Longitude, CaptureMetadata_AccuracyMeters
                    FROM dbo.ReportSupplementEvidence
                    WHERE ReportId = report.Id AND VerificationState = {(int)EvidenceVerificationState.Verified}
                        AND CaptureMetadata_LocationSource IN ({(int)EvidenceLocationSource.Capture}, {(int)EvidenceLocationSource.Exif})
                ) AS evidence
                CROSS APPLY (
                    SELECT CASE WHEN evidence.Latitude BETWEEN -90 AND 90 AND evidence.Longitude BETWEEN -180 AND 180
                        THEN geography::Point({latitude}, {longitude}, 4326).STDistance(
                            geography::Point(evidence.Latitude, evidence.Longitude, 4326))
                    END AS DistanceMeters
                ) AS measured
                WHERE report.Id <> {source.ReportId} AND measured.DistanceMeters <= {radiusMeters}
                  AND ({eligibleForLink} = 0 OR (incident.Id <> {source.CaseId}
                       AND incident.Status IN ({(int)IncidentCaseStatus.Open}, {(int)IncidentCaseStatus.AwaitingEvidence})))
            ) AS ranked
            WHERE ranked.EvidenceRank = 1 AND (
                ranked.DistanceMeters > {afterDistance}
                OR (ranked.DistanceMeters = {afterDistance} AND ranked.TimeDeltaMilliseconds > {afterTime})
                OR (ranked.DistanceMeters = {afterDistance} AND ranked.TimeDeltaMilliseconds = {afterTime}
                    AND ranked.ReportId > {afterReport}))
            ORDER BY ranked.DistanceMeters, ranked.TimeDeltaMilliseconds, ranked.ReportId
            """).ToArrayAsync(token);
    }
}
