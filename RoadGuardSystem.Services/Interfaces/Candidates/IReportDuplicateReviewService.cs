using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Reports;

namespace RoadGuardSystem.Services.Candidates;

public interface IReportDuplicateReviewService
{
    Task<ReportDuplicateReviewResult> ListAsync(Guid actorId, UserRoleCode role, Guid projectId,
        int limit, string? cursor, CancellationToken token);
}

public sealed record ReportDuplicateReviewResult(int Status, string? Code = null, ReportDuplicateReviewPageDto? Value = null);
