using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class FieldPointOfflineMigrationTests
{
    [Fact]
    public async Task EmptyRoundTripRestoresNativeReceiptScopeAndUnknownTriggerStopsUpgrade()
    {
        await using var sql = new AuthenticationSqlServerFixture();
        const string previous = "20261219231605_FieldPointIncidentDispositions";
        await sql.InitializeAtMigrationAsync(previous);
        await using var db = sql.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        var original = await db.Database.SqlQuery<string>($"SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.TR_OfflineOperationResults_Scope')) AS [Value]").SingleAsync();
        await migrator.MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
        await migrator.MigrateAsync(previous);
        var restored = await db.Database.SqlQuery<string>($"SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.TR_OfflineOperationResults_Scope')) AS [Value]").SingleAsync();
        Assert.Equal(original.Replace("ALTER TRIGGER", "CREATE TRIGGER", StringComparison.Ordinal).Trim(), restored.Replace("ALTER TRIGGER", "CREATE TRIGGER", StringComparison.Ordinal).Trim());
        await migrator.MigrateAsync();
        await migrator.MigrateAsync(previous);
        // An unknown predicate change must fail closed, even on an otherwise empty owned database.
        await db.Database.ExecuteSqlRawAsync("ALTER TRIGGER [TR_OfflineOperationResults_Scope] ON [OfflineOperationResults] AFTER INSERT AS BEGIN SET NOCOUNT ON; THROW 59999, 'Owned migration negative probe', 1; END");
        var rejected = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync());
        Assert.Equal(53326, rejected.Number);
        Assert.DoesNotContain("20261220000320_OfflineFieldPointBindings", await db.Database.GetAppliedMigrationsAsync());
    }
}
