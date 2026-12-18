using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Persistence;

public sealed class DisplayCodeUpgradeTests(SqlServerTestFixture sql) : IClassFixture<SqlServerTestFixture>
{
    [Fact]
    public async Task UpgradeAndRollbackPreserveLegacyLookupsAndScopedChildCodes()
    {
        var options = new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer(sql.ConnectionString, p => p.UseNetTopologySuite()).Options;
        await using var db = new RoadGuardDbContext(options);
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !Directory.Exists(Path.Combine(dir.FullName, "planning"))) dir = dir.Parent;
        async Task<string> Script(string name) => await File.ReadAllTextAsync(
            Path.Combine(dir!.FullName, "planning", "development", $"RC4-PM13-{name}.sql"));
        var project = Guid.NewGuid();
        var route = Guid.NewGuid();
        var mission = Guid.NewGuid();
        var leg = Guid.NewGuid();
        var snapshot = JsonSerializer.Serialize(new { legs = new[] { new { legId = leg } } });
        await db.Database.ExecuteSqlRawAsync("""
            CREATE TABLE dbo.CrewTaskRoutes(ProjectId uniqueidentifier,Id uniqueidentifier);
            CREATE TABLE dbo.DroneMissions(ProjectId uniqueidentifier,Id uniqueidentifier,Snapshot nvarchar(max));
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskRoutes VALUES({project},{route});
            INSERT dbo.DroneMissions VALUES({project},{mission},{snapshot});
            """);
        await db.Database.ExecuteSqlRawAsync(await Script("Codes"));
        Task<string?> Code(string kind, Guid id) => DisplayCodes.GetAsync(db, kind, id, default);
        var legacy = await Code("MISSION", mission);
        Assert.Equal(5, legacy!.Length);
        var upgrade = await Script("CodesSix");
        await db.Database.ExecuteSqlRawAsync(upgrade);
        var routeCode = await Code("ROUTE", DisplayCodes.ChildKey(project, route));
        var legCode = await Code("LEG", DisplayCodes.ChildKey(mission, leg));
        Assert.Equal(6, routeCode!.Length);
        Assert.Equal(6, legCode!.Length);
        var second = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.DroneMissions VALUES({project},{second},{snapshot})");
        var current = await Code("MISSION", second);
        Assert.Matches("^[A-HJ-NP-Z2-9]{6}$", current!);
        var sibling = await Code("LEG", DisplayCodes.ChildKey(second, leg));
        Assert.Equal(6, sibling!.Length);
        Assert.NotEqual(legCode, sibling);
        var added = Guid.NewGuid();
        var updated = JsonSerializer.Serialize(new { legs = new[] { new { legId = leg }, new { legId = added } } });
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissions SET Snapshot={updated} WHERE Id={mission}");
        Assert.Equal(6, (await Code("LEG", DisplayCodes.ChildKey(mission, added)))!.Length);
        await db.Database.ExecuteSqlRawAsync(upgrade);
        Assert.Equal(legCode, await Code("LEG", DisplayCodes.ChildKey(mission, leg)));
        Assert.Equal(routeCode, await Code("ROUTE", DisplayCodes.ChildKey(project, route)));
        var forced = upgrade.Replace("CONVERT(int,CRYPT_GEN_RANDOM(4)) & 1073741823",
            "CASE WHEN @attempt=1 THEN 0 ELSE CONVERT(int,CRYPT_GEN_RANDOM(4)) & 1073741823 END");
        Assert.NotEqual(upgrade, forced);
        await db.Database.ExecuteSqlRawAsync(forced);
        async Task<string?> Assign(Guid id)
        {
            await using var connection = new RoadGuardDbContext(options);
            await using var tx = await connection.Database.BeginTransactionAsync();
            await connection.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.AssignDisplayCode 'TASK',{id},{project}");
            await tx.CommitAsync();
            return await DisplayCodes.GetAsync(connection, "TASK", id, default);
        }

        var first = Guid.NewGuid();
        var both = await Task.WhenAll(Assign(first), Assign(Guid.NewGuid()));
        Assert.Contains("AAAAAA", both);
        Assert.All(both, code => Assert.Equal(6, code!.Length));
        Assert.NotEqual(both[0], both[1]);
        Assert.Equal(both[0], await Assign(first));
        await db.Database.ExecuteSqlRawAsync(await Script("CodesSix.rollback"));
        Assert.Equal(mission, await DisplayCodes.FindAsync(db, "MISSION", project, legacy.ToLowerInvariant(), default));
        Assert.Equal(second, await DisplayCodes.FindAsync(db, "MISSION", project, $" {current!.ToLowerInvariant()} ", default));
        Assert.Null(await DisplayCodes.FindAsync(db, "MISSION", Guid.NewGuid(), current, default));
        var last = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.DroneMissions VALUES({project},{last},{snapshot})");
        Assert.Equal(5, (await Code("MISSION", last))!.Length);
    }
}
