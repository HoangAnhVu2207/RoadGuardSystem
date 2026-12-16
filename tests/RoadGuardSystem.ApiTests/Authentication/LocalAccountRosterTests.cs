using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.Repositories.Seeding;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

public sealed class LocalAccountRosterTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task FreshRosterSupportsAllFiveRolesAndDoesNotResetOnReplay()
    {
        await using var db = sql.CreateDbContext();
        var roster = IdentityRoleSeedStep.CanonicalRoles.ToDictionary(x => x.Code,
            x => new[] { $"first-{x.Code}@example.test", $"second-{x.Code}@example.test" });
        var password = "Local!" + Guid.NewGuid().ToString("N");
        var invalid = roster.ToDictionary(p => p.Key, p => p.Value.ToArray());
        invalid.Values.Last()[1] = invalid.Values.First()[0];
        await Assert.ThrowsAsync<ArgumentException>(() => LocalAccountRoster.SeedAsync(db, invalid, password));
        Assert.Empty(await db.Users.ToArrayAsync());
        await LocalAccountRoster.SeedAsync(db, roster, password);
        var first = await db.Users.AsNoTracking().OrderBy(x => x.Id).Select(x => x.PasswordHash).ToListAsync();
        Assert.Equal(10, first.Count);
        await LocalAccountRoster.SeedAsync(db, roster, password);
        await Assert.ThrowsAsync<InvalidOperationException>(() => LocalAccountRoster.SeedAsync(db, roster, password + "1"));
        Assert.Equal(first, await db.Users.AsNoTracking().OrderBy(x => x.Id).Select(x => x.PasswordHash).ToListAsync());
        Assert.Equal(5, await db.Roles.CountAsync());
        Assert.Equal(FixedDefectCatalog.Codes.Order(), (await db.DefectTypes.Where(x => x.IsActive).Select(x => x.Code).ToListAsync()).Order());
        Assert.False(await db.Projects.AnyAsync());
        Assert.False(await db.Defects.AnyAsync());
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        foreach (var (role, emails) in roster)
            foreach (var email in emails)
            {
                var expected = UserRoleCodeExtensions.FromDbCode(role);
                Assert.Equal(expected, (await db.Users.AsNoTracking().SingleAsync(x => x.Email == email)).RoleCode);
                using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
                var web = expected is UserRoleCode.Supervisor or UserRoleCode.ProjectManager;
                if (web) await WebCookieTestClient.RefreshCsrf(client);
                using var response = await client.PostAsJsonAsync(web ? "/api/v1/auth/web/login" : "/api/v1/auth/login",
                    new { email, password });
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
    }
}
