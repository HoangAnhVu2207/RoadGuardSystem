using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;

namespace RoadGuardSystem.ApiTests.Reports;

internal static class ReporterSupplementSchema
{
    internal static async Task EnsureAsync(AuthenticationSqlServerFixture sql)
    {
        _ = sql.GetOwnedSeedDatabaseIdentity();
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(
            CrewTaskRouteTestData.SchemaPath("RC4-BE-B4.schema.sql")));
    }
}
