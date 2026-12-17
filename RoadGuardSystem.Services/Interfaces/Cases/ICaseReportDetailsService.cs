using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Cases;
using RoadGuardSystem.Repositories.Cases;

namespace RoadGuardSystem.Services.Cases;

public sealed record CaseReportDetailResult(int Status, string? Code = null, CaseReportDetailPageDto? Page = null,
    CaseEvidenceContent? Content = null);

public sealed record CasePreviewResult(int Status, string? Code = null, string? MediaType = null,
    CasePreviewVersion? Version = null, Stream? Stream = null);
public sealed record CasePreviewGrant(CasePreviewVersion Version, DateTimeOffset ExpiresAt);

public interface ICaseReportDetailsService
{
    Task<CasePreviewResult> PreviewAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid fileId,
        CasePreviewGrant? grant, CancellationToken token);
    Task<CaseReportDetailResult> ReadAsync(Guid actor, UserRoleCode role, Guid caseId, int limit, string? cursor,
        CancellationToken token, string? search = null);
    Task<CaseReportDetailResult> DownloadAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Guid evidenceId, CancellationToken token);
}
