using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.DTOs.Reports;

namespace RoadGuardSystem.Services.Candidates;

public interface IReportPossibleMatchesService
{
    Task<ReportPossibleMatchesResult> ReadAsync(Guid actor, UserRoleCode role, Guid projectId, Guid reportId,
        Guid evidenceId, int limit, string? cursor, CancellationToken token);
}

public sealed record ReportPossibleMatchesResult(int Status, string? Code = null, PossibleReportMatchPageDto? Value = null);
