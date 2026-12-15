using Microsoft.EntityFrameworkCore;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal static class NormalRepairSchema
{
    public static async Task<bool> HasFollowUpAsync(RoadGuardDbContext db, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.NormalRepairRecurrences', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairWithdrawals', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;

    public static async Task<bool> IsAvailableAsync(RoadGuardDbContext db, CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairPlanRevisions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairPlanItems', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairClaims', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairRounds', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairRoundItems', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairObligationLinks', N'U') IS NOT NULL
                THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;
}
