using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Sandbox;
using RoadGuardSystem.Repositories.Seeding.Sandbox;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

public sealed class HandoffRestartTests
{
    [Fact]
    public async Task OwnedR4RestartPreservesAccountsAndRejectsForeignOrDamagedInstallations()
    {
        await using var sandbox = new SandboxScenarioContext();
        await sandbox.InitializeCoreAsync();
        await using var db = sandbox.Fixture.CreateDbContext();
        var identity = sandbox.Fixture.GetOwnedSeedDatabaseIdentity();
        var server = await db.Database.SqlQueryRaw<string>(
            "SELECT CONVERT(nvarchar(128),SERVERPROPERTY('ServerName')) AS [Value]").SingleAsync();
        var target = new SandboxSeedTarget("Test", identity.DatabaseName, server, identity.OwnerId, identity.ContainerId);
        var user = await db.Users.OrderBy(x => x.Id).FirstAsync();
        user.DisplayName = "Edited locally";
        await db.SaveChangesAsync();
        var count = await db.Users.CountAsync();
        Task<SandboxSeedOutcome> Restart(SandboxSeedTarget owner) =>
            SandboxSyntheticSeeder.InitializeHandoffAsync(db, owner, sandbox.Catalog, sandbox.Credentials);
        Assert.False((await Restart(target)).Initialized);

        // Same SQL order and installation receipt as the R4 local team's Start-Test.ps1.
        var installer = new List<string>();
        foreach (var part in new[] { "B1.schema", "B2.routes", "B2.schema", "B3.schema", "B3.captures",
                     "B4.schema", "B5.schema", "B6.schema" })
            installer.Add(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath($"RC4-BE-{part}.sql")));
        installer.Add("""
            CREATE TABLE dbo.RoadGuardR4TeamSchema (InstalledAt datetimeoffset NOT NULL DEFAULT SYSUTCDATETIME());
            INSERT dbo.RoadGuardR4TeamSchema DEFAULT VALUES;
            """);
        await db.Database.ExecuteSqlRawAsync(string.Join("\n", installer));

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SandboxSyntheticSeeder.InitializeAsync(db, target, sandbox.Catalog, sandbox.Credentials));
        Assert.False((await Restart(target)).Initialized);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(
            CrewTaskRouteTestData.SchemaPath("RC4-WEB-PM-06.schema.sql")));
        Assert.False((await Restart(target)).Initialized);
        Assert.Equal(count, await db.Users.CountAsync());
        Assert.Equal("Edited locally", (await db.Users.AsNoTracking().SingleAsync(x => x.Id == user.Id)).DisplayName);
        foreach (var key in new[] { "supervisor", "pm-a", "operator-a", "crew-a", "reporter-a" })
        {
            using var client = await sandbox.LoginAsync(key);
            Assert.NotNull(client.DefaultRequestHeaders.Authorization);
        }
        Assert.Equal("TargetRejected", (await Assert.ThrowsAsync<InvalidOperationException>(
            () => Restart(target with { OwnerId = Guid.NewGuid() }))).Message);

        var changed = new SandboxCredentialInput(sandbox.Credentials.BundleId, sandbox.Catalog.Version,
            sandbox.Credentials.Passwords.ToDictionary(entry => entry.Key, entry => entry.Value + "changed"));
        Assert.Equal("CredentialMismatch", (await Assert.ThrowsAsync<InvalidOperationException>(() =>
            SandboxSyntheticSeeder.InitializeHandoffAsync(db, target, sandbox.Catalog, changed))).Message);
        await db.Database.ExecuteSqlRawAsync("GRANT SELECT ON dbo.DroneMissions TO public");
        Assert.Equal("TargetRejected", (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        await db.Database.ExecuteSqlRawAsync("REVOKE SELECT ON dbo.DroneMissions FROM public");
        await db.Database.ExecuteSqlRawAsync("GRANT SELECT TO public");
        Assert.Equal("TargetRejected", (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        await db.Database.ExecuteSqlRawAsync("REVOKE SELECT FROM public");
        await db.Database.ExecuteSqlRawAsync("INSERT dbo.RoadGuardR4TeamSchema VALUES ('2000-01-01')");
        Assert.Equal("SchemaMismatch: R4 installation receipt",
            (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        await db.Database.ExecuteSqlRawAsync("DELETE dbo.RoadGuardR4TeamSchema WHERE InstalledAt='2000-01-01'");
        Assert.False((await Restart(target)).Initialized);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.DroneMissions ADD Unexpected int NULL");
        Assert.StartsWith("SchemaMismatch", (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE dbo.DroneMissions DROP COLUMN Unexpected");
        Assert.False((await Restart(target)).Initialized);

        await db.Database.ExecuteSqlRawAsync("CREATE TABLE dbo.UnknownExtension (Id int NOT NULL)");
        Assert.StartsWith("SchemaMismatch", (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        await db.Database.ExecuteSqlRawAsync("DROP TABLE dbo.UnknownExtension; DROP TABLE dbo.DroneStripConfirmations;");
        Assert.StartsWith("SchemaMismatch", (await Assert.ThrowsAsync<InvalidOperationException>(() => Restart(target))).Message);
        Assert.Equal(count, await db.Users.CountAsync());
    }
}
