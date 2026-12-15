using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Migrations;

public sealed class Rc4FreshDatabaseRestoreTests
{
    private static readonly string[] Parts =
    [
        "B1.schema", "B2.routes", "B2.schema", "B3.schema", "B3.captures",
        "B4.schema", "B5.schema", "B6.schema", "B0.catalog"
    ];

    [Fact]
    public async Task FreshEfDatabaseAcceptsRc4ScriptsAndCanBeRestoredFromChecksummedBackup()
    {
        await using var fixture = new SqlServerTestFixture(createSpatialProbeSchema: false);
        await fixture.InitializeAsync();
        var (_, _, database) = fixture.GetOwnedSeedDatabaseIdentity();
        var options = new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer(fixture.ConnectionString, sql => sql.UseNetTopologySuite()).Options;
        await using (var db = new RoadGuardDbContext(options))
        {
            await db.Database.MigrateAsync();
            await using var transaction = await db.Database.BeginTransactionAsync();
            foreach (var part in Parts)
            {
                var path = SchemaPath($"RC4-BE-{part}.sql");
                await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(path));
            }
            await transaction.CommitAsync();
            await VerifyAsync(db);
        }

        var backup = $"/var/opt/mssql/data/rg-rc4-{Guid.NewGuid():N}.bak";
        var masterTarget = new SqlConnectionStringBuilder(fixture.ConnectionString) { InitialCatalog = "master" };
        await using var master = new SqlConnection(masterTarget.ConnectionString);
        await master.OpenAsync();
        await using var command = master.CreateCommand();
        command.CommandTimeout = 180;
        command.Parameters.AddWithValue("@backup", backup);
        command.CommandText = $"BACKUP DATABASE [{database}] TO DISK=@backup WITH COPY_ONLY, INIT, CHECKSUM;";
        await command.ExecuteNonQueryAsync();
        command.CommandText = "RESTORE VERIFYONLY FROM DISK=@backup WITH CHECKSUM;";
        await command.ExecuteNonQueryAsync();
        await fixture.DropDatabaseByNameAsync(database);
        Assert.False(await fixture.DatabaseExistsAsync(database));
        command.CommandText = $"RESTORE DATABASE [{database}] FROM DISK=@backup WITH CHECKSUM, RECOVERY;";
        await command.ExecuteNonQueryAsync();

        await using var restored = new RoadGuardDbContext(options);
        await VerifyAsync(restored);
    }

    private static async Task VerifyAsync(RoadGuardDbContext db)
    {
        Assert.Empty(await db.Database.GetPendingMigrationsAsync());
        var codes = await db.DefectTypes.Where(type => type.IsActive).Select(type => type.Code).ToListAsync();
        Assert.Equal(FixedDefectCatalog.Codes.Order(StringComparer.Ordinal), codes.Order(StringComparer.Ordinal));
        Assert.Equal(8, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.tables WHERE schema_id=SCHEMA_ID('dbo')
            AND name IN ('ProjectFastTrackPolicyHeads','CrewTaskRoutes','CrewTasks','CrewTaskResults',
                         'CrewTaskCaptureSources','ReporterVerificationPoints','NormalRepairPackages','DroneMissions')
            """).SingleAsync());
    }

    private static string SchemaPath(string file, [System.Runtime.CompilerServices.CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../../../planning/development", file));
}
