using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Reports;

namespace RoadGuardSystem.Repositories.Implementations.Reports;

public sealed class ReportDuplicateScanEnqueuer(RoadGuardDbContext db, IConfiguration configuration) : IReportDuplicateScanEnqueuer
{
    public async Task EnqueueAsync(Guid projectId, IEnumerable<Guid> reportIds, DateTimeOffset now, CancellationToken token)
    {
        if (!configuration.GetValue<bool>(ReportDuplicateReview.FeatureKey)) return;
        if (db.Database.CurrentTransaction is null)
            throw new InvalidOperationException("Duplicate scan enqueue requires the source transaction.");

        foreach (var id in reportIds.Distinct().Order())
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.ReportDuplicateScanWork WITH (UPDLOCK,HOLDLOCK)
                SET Generation = Generation + 1, AvailableAt = {now}, Attempt = 0,
                    LeaseToken = NULL, LeaseUntil = NULL, LastCode = NULL
                WHERE ProjectId = {projectId} AND ReportId = {id};

                IF @@ROWCOUNT = 0
                    INSERT INTO dbo.ReportDuplicateScanWork
                        (ProjectId, ReportId, Generation, CompletedGeneration, AvailableAt, Attempt)
                    VALUES ({projectId}, {id}, 1, 0, {now}, 0);
                """, token);
        }
    }
}
