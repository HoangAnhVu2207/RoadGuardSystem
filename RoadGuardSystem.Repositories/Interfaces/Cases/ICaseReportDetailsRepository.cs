using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Cases;

public sealed record CaseEvidenceRow(Guid Id, Guid FileId, string FileVersion, Guid? SupplementId,
    DateTimeOffset? CapturedAt, string LocationSource, decimal? Latitude, decimal? Longitude, decimal? AccuracyMeters);
public sealed record CaseSupplementRow(Guid Id, string Description, DateTimeOffset ReceivedAt,
    IReadOnlyList<CaseEvidenceRow> Evidence);
public sealed record CaseProgressRow(string PublicStatus, int Completed, int Total);
public sealed record CaseReportRow(Guid Id, Guid ReporterUserId, string ReporterDisplayName, string? ReporterPhoneNumber,
    bool ReporterPhoneNumberConfirmed, string Description, DateTimeOffset ReceivedAt,
    IReadOnlyList<CaseEvidenceRow> OriginalEvidence, IReadOnlyList<CaseSupplementRow> Supplements, CaseProgressRow Progress, string? CaseCode, string? ReportCode);
public sealed record CaseReportRows(IReadOnlyList<CaseReportRow> Items, bool HasMore);
public sealed record CaseEvidenceContent(Stream Stream, string MediaType, string FileVersion);

public sealed record CasePreviewVersion(Guid LinkId, string CaseVersion, string ReportVersion, string FileVersion);
public sealed record CasePreviewFile(string MediaType, string ObjectKey, CasePreviewVersion Version);

public interface ICaseReportDetailsRepository
{
    Task<CasePreviewFile> PreviewAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid fileId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
    Task<CaseReportRows> ReadAsync(Guid actor, UserRoleCode role, Guid caseId, DateTimeOffset? beforeReceivedAt,
        Guid? beforeReportId, int take, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token, string? search = null, string? sort = null);
    Task<CaseEvidenceContent> DownloadAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Guid evidenceId, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token);
}
