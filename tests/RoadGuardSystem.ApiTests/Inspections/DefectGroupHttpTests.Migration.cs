using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using Xunit;
namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class DefectGroupHttpTests
{
    [Fact]
    public async Task MigrationScriptUpgradeEmptyRoundTripAndRetainedDataDowngradeGuard()
    {
        await using var fixture = new AsyncFixture();
        await fixture.Sql.InitializeAtMigrationAsync("20261219202254_FieldRepairPoints");
        await using var db = fixture.Sql.CreateDbContext();
        var migrator = db.GetService<IMigrator>();
        var all = db.Database.GetMigrations().ToArray();
        const string latest = "20261220112707_DefectGroupMeasurementBatch";
        var previous = all[Array.IndexOf(all, latest) - 1];
        await migrator.MigrateAsync(previous);
        var script = migrator.GenerateScript(previous, latest);
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "RoadGuardSystem.slnx"))) directory = directory.Parent!;
        var output = Path.Combine(directory.FullName, "artifacts", "defect-group-batch", "migration");
        Directory.CreateDirectory(output);
        await File.WriteAllTextAsync(Path.Combine(output, "upgrade.sql"), script);
        await File.WriteAllTextAsync(Path.Combine(output, "downgrade-empty-only.sql"), migrator.GenerateScript(latest, previous));
        await using (var connection = new SqlConnection(fixture.Sql.ConnectionString))
        {
            await connection.OpenAsync();
            foreach (var batch in Regex.Split(script, @"^\s*GO\s*\r?$", RegexOptions.Multiline | RegexOptions.IgnoreCase).Where(x => !string.IsNullOrWhiteSpace(x)))
            {
                await using var command = connection.CreateCommand(); command.CommandText = batch;
                await command.ExecuteNonQueryAsync();
            }
        }
        Assert.Contains(latest, await db.Database.GetAppliedMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        await migrator.MigrateAsync(previous);
        Assert.DoesNotContain(latest, await db.Database.GetAppliedMigrationsAsync());
        await migrator.MigrateAsync(latest);
        var user = await fixture.Sql.CreateUserAsync($"migration-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString(), "Migration guard", null, 32648, null, null, DateTimeOffset.UtcNow);
        db.AddRange(project, DefectGroup.Create(Guid.NewGuid(), project.Id, "Retained group", user.Id, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(previous));
        Assert.Equal(53291, error.Number);
        Assert.Contains(latest, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(1, await db.Set<DefectGroup>().CountAsync());
    }
    private sealed class AsyncFixture : IAsyncDisposable
    {
        internal AuthenticationSqlServerFixture Sql { get; } = new();
        public ValueTask DisposeAsync() => new(Sql.DisposeAsync());
    }
}
