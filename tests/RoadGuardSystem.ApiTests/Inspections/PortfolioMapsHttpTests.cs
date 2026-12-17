using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Surveys;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.BusinessObjects.Warranties;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class PortfolioMapsHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task PortfolioMapsFilterBeforePagingKeepCoordinatesAndBindViewport()
    {
        await using var db = sql.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var foreign = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var supervisor = await sql.CreateUserAsync($"ops-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await InstallSchemaAsync(db, "RC4-BE-B4.schema.sql");
        await InstallSchemaAsync(db, "RC4-BE-B5.schema.sql");
        await InstallSchemaAsync(db, "RC4-ROUTE-SETUP.schema.sql");

        var now = DateTimeOffset.UtcNow;
        var firstRoute = await db.Database.SqlQuery<Guid>($"""
            SELECT RouteId AS [Value] FROM dbo.CrewTasks WHERE Id={seed.Task}
            """).SingleAsync();
        var road = RoadSection.Create(Guid.NewGuid(), seed.Project, "OPS-A", "Đường Đèo Mẫu");
        var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
            new LineString([new(500000, 1100000), new(500100, 1100000)]) { SRID = 32648 }, now, "Operations fixture");
        var type = DefectType.Create("OPS-" + Guid.NewGuid().ToString("N"), "Mặt đường đứt");
        var defect = Defect.Create(Guid.NewGuid(), seed.Project, version.Id, null, type.Code, null, DefectSeverity.High,
            DefectStatus.Verified, new Point(106.7, 10.77) { SRID = 4326 }, now);
        db.AddRange(road, version, type, defect);
        await db.SaveChangesAsync();

        var sharedRoute = Guid.NewGuid();
        await CrewTaskRouteTestData.InsertSection(db, seed.Project, firstRoute, 0, (road.Id, version.Id));
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, sharedRoute, "fixture-operations", [(road.Id, version.Id)]);
        await InstallSchemaAsync(db, "RC4-PM13-Codes.sql");
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        using var outsider = await WebCookieTestClient.Login(factory, foreign.ManagerEmail);
        using var sup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        const string root = "/api/v1/projects/operations";
        var pins = $"{root}/defect-pins?projectIds={seed.Project}&bbox=106,10,107,11&status=VERIFIED";
        var pin = Assert.Single((await pm.GetFromJsonAsync<JsonElement>(pins)).GetProperty("items").EnumerateArray());
        Assert.Equal(defect.Id, pin.GetProperty("defectId").GetGuid());
        Assert.Equal(106.7, pin.GetProperty("coordinates")[0].GetDouble());
        Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(pins)).StatusCode);
        Assert.Empty((await pm.GetFromJsonAsync<JsonElement>(pins.Replace("106,10,107,11", "105,10,106,11"))).GetProperty("items").EnumerateArray());
        var routes = $"{root}/route-geometries?projectIds={seed.Project}&bbox=100,5,110,15&limit=1";
        var page = await sup.GetFromJsonAsync<JsonElement>(routes);
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        Assert.Equal(HttpStatusCode.BadRequest, (await sup.GetAsync(routes.Replace("100,5", "101,6") + "&cursor=" + cursor)).StatusCode);
        var another = await sup.GetFromJsonAsync<JsonElement>(routes + "&cursor=" + cursor);
        Assert.NotEqual(page.GetProperty("items")[0].GetProperty("routeId").GetGuid(),
            another.GetProperty("items")[0].GetProperty("routeId").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync(routes.Replace("100,5", "90,5"))).StatusCode);
        var one = await pm.GetFromJsonAsync<JsonElement>(routes + $"&routeIds={sharedRoute}");
        var item = Assert.Single(one.GetProperty("items").EnumerateArray());
        Assert.Equal("fixture-operations", item.GetProperty("geometryVersion").GetString());
        Assert.Equal(version.Id, item.GetProperty("sections")[0].GetProperty("roadSectionVersionId").GetGuid());
    }

    private static Task<int> InstallSchemaAsync(RoadGuardDbContext db, string schema) =>
        db.Database.ExecuteSqlRawAsync(File.ReadAllText(CrewTaskRouteTestData.SchemaPath(schema)));
}
