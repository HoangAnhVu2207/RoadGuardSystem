using Microsoft.EntityFrameworkCore;
namespace RoadGuardSystem.Repositories.Models.Huy01;

public sealed class ReporterVerificationPoint
{
    public Guid Id { get; init; }
    public Guid ProjectId { get; init; }
    public Guid CaseId { get; init; }
    public Guid ReportId { get; init; }
    public Guid RoadSectionVersionId { get; init; }
    public Guid EvidenceId { get; init; }
    public decimal Latitude { get; init; }
    public decimal Longitude { get; init; }
    public decimal AccuracyMeters { get; init; }
    public required string ReportVersion { get; init; }
    public DateTimeOffset CreatedAt { get; init; }
    public static Task<bool> IsAvailableAsync(RoadGuardDbContext db, CancellationToken ct)
     => db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.ReporterVerificationPoints', N'U') IS NULL OR OBJECT_ID(N'dbo.ReporterFieldSources', N'U') IS NULL OR OBJECT_ID(N'dbo.PointDefectLinks', N'U') IS NULL OR OBJECT_ID(N'dbo.CaseFieldConclusionEvidence', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync(ct);
}
