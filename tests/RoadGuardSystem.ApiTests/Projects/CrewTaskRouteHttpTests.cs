using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using Xunit;
using static RoadGuardSystem.ApiTests.Infrastructure.CrewTaskRouteTestData;

namespace RoadGuardSystem.ApiTests.Projects;

[Collection(AuthenticationApiFixture.Name)]
public sealed class CrewTaskRouteHttpTests(AuthenticationSqlServerFixture sql)
{
    private static readonly DateOnly Since = new(2000, 1, 1);

    [Fact]
    public async Task RouteDiscoveryAndDetailExposeTheirWebContracts()
    {
        await using var factory = new CustomWebApplicationFactory("Development");
        using var client = factory.CreateClient();
        var document = await client.GetFromJsonAsync<JsonElement>("/swagger/v1/swagger.json");
        const string path = "/api/v1/projects/{projectId}/routes";
        var paths = document.GetProperty("paths");
        var list = paths.GetProperty(path).GetProperty("get");
        Assert.Equal("ListProjectRoutes", list.GetProperty("operationId").GetString());
        Assert.Contains(list.GetProperty("security").EnumerateArray(), requirement => requirement.TryGetProperty("WebSession", out _));
        Assert.Contains(list.GetProperty("security").EnumerateArray(), requirement => requirement.TryGetProperty("Bearer", out _));
        Assert.Equal("W39", paths.GetProperty(path + "/{routeId}").GetProperty("get").GetProperty("operationId").GetString());
        var schemas = document.GetProperty("components").GetProperty("schemas");
        var section = schemas.GetProperty("CrewTaskRouteSectionDto").GetProperty("properties");
        Assert.Equal("uuid", section.GetProperty("roadSectionVersionId").GetProperty("format").GetString());
    }

    [Fact]
    public async Task ReadsOnlyTheSelectedProjectRouteWithOrderedSectionsAndWarranty()
    {
        await using var db = sql.CreateDbContext();
        var (project, manager) = await SeedProject(db);
        var (otherProject, _) = await SeedProject(db);
        var route = Guid.NewGuid();
        var anotherRoute = Guid.NewGuid();
        var foreignRoute = Guid.NewGuid();
        var invalidGeometry = Guid.NewGuid();
        var firstSections = await SeedSections(db, project);
        var secondSections = await SeedSections(db, project);
        var foreignSections = await SeedSections(db, otherProject);
        await InstallSchema(db);
        await SeedRoute(db, project, route, "g1", firstSections);
        await SeedRoute(db, project, anotherRoute, "g2", secondSections);
        await SeedRoute(db, otherProject, foreignRoute, "other", foreignSections);
        await SeedRoute(db, project, invalidGeometry, "g3", firstSections, "{\"coordinates\":[]}");
        var crossProject = await Assert.ThrowsAsync<SqlException>(() => InsertSection(db, project, route, 2, foreignSections[0]));
        Assert.Equal(547, crossProject.Number);
        var crossVersion = await Assert.ThrowsAsync<SqlException>(() =>
            InsertSection(db, project, route, 2, (secondSections[0].Id, firstSections[0].VersionId)));
        Assert.Equal(547, crossVersion.Number);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var payload = await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, route));
        Assert.Equal(route, payload.GetProperty("routeId").GetGuid());
        Assert.Equal("g1", payload.GetProperty("geometryVersion").GetString());
        Assert.Equal(106.7, payload.GetProperty("centerline")[0][0].GetDouble());
        var sections = payload.GetProperty("sections");
        Assert.Equal(firstSections.Select(section => section.Id), sections.EnumerateArray().Select(section => section.GetProperty("sectionId").GetGuid()));
        Assert.Equal(firstSections.Select(section => section.VersionId),
            sections.EnumerateArray().Select(section => section.GetProperty("roadSectionVersionId").GetGuid()));
        Assert.Equal(100, sections[1].GetProperty("fromM").GetDouble());
        Assert.Equal(200, sections[1].GetProperty("toM").GetDouble());
        Assert.Equal(7, sections[1].GetProperty("widthM").GetDouble());
        Assert.Equal(Warranty.AddDays(1), sections[1].GetProperty("warrantyEndsAt").GetDateTimeOffset());
        Assert.Equal(Warranty, payload.GetProperty("warrantyEndsAt").GetDateTimeOffset());
        Assert.Equal("g2", (await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, anotherRoute))).GetProperty("geometryVersion").GetString());
        await AssertProblem(pm, RouteUrl(project, firstSections[0].Id), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(pm, RouteUrl(project, foreignRoute), HttpStatusCode.NotFound, "not_found");
        await AssertProblem(pm, RouteUrl(project, invalidGeometry), HttpStatusCode.NotFound, "not_found");

        var supUser = await User(UserRoleCode.Supervisor);
        using var sup = await WebCookieTestClient.Login(factory, supUser.Email!);
        Assert.Equal(route, (await sup.GetFromJsonAsync<JsonElement>(RouteUrl(project, route))).GetProperty("routeId").GetGuid());
        await AssertProblem(pm, RouteUrl(otherProject, foreignRoute), HttpStatusCode.Forbidden, "access_forbidden");
        using var anonymous = factory.CreateClient();
        await AssertProblem(anonymous, RouteUrl(project, route), HttpStatusCode.Unauthorized, "unauthenticated");
        await AssertProblem(pm, RouteUrl(project, Guid.Empty), HttpStatusCode.BadRequest, "bad_request");
    }

    [Fact]
    public async Task DiscoversOnlyReadableProjectRoutesWithoutInferringRoutesFromRoadSections()
    {
        await using var db = sql.CreateDbContext();
        var (project, manager) = await SeedProject(db);
        var (otherProject, _) = await SeedProject(db);
        var sections = await SeedSections(db, project);
        await InstallSchema(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var path = $"/api/v1/projects/{project}/routes";
        var empty = await pm.GetFromJsonAsync<JsonElement>(path);
        Assert.Empty(empty.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, empty.GetProperty("nextCursor").ValueKind);

        // SQL Server orders these IDs by the last group. Skip the invalid mapping between both pages.
        var firstId = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var secondId = Guid.Parse("00000000-0000-0000-0000-000000000003");
        await SeedRoute(db, project, secondId, "g2", sections);
        await SeedRoute(db, project, Guid.Parse("00000000-0000-0000-0000-000000000002"), "invalid", sections, "[]");
        await SeedRoute(db, project, firstId, "g1", sections);
        await SeedRoute(db, project, Guid.NewGuid(), "unmapped", []);
        await SeedRoute(db, otherProject, Guid.NewGuid(), "other", await SeedSections(db, otherProject));

        var first = await pm.GetFromJsonAsync<JsonElement>(path + "?limit=1");
        var item = Assert.Single(first.GetProperty("items").EnumerateArray());
        Assert.Equal(firstId, item.GetProperty("routeId").GetGuid());
        Assert.Equal("g1", item.GetProperty("geometryVersion").GetString());
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        var next = await pm.GetFromJsonAsync<JsonElement>(path + "?limit=1&cursor=" + Uri.EscapeDataString(cursor));
        var last = Assert.Single(next.GetProperty("items").EnumerateArray());
        Assert.Equal(secondId, last.GetProperty("routeId").GetGuid());
        Assert.Equal("g2", last.GetProperty("geometryVersion").GetString());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        var detail = await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, secondId));
        Assert.Equal("g2", detail.GetProperty("geometryVersion").GetString());
        Assert.False(detail.TryGetProperty("requiredStrips", out _));

        // A new section version does not change either route until its mapping is republished.
        var previous = await db.RoadSectionVersions.SingleAsync(row => row.Id == sections[0].VersionId);
        previous.ClearCurrent();
        await db.SaveChangesAsync();
        var changed = RoadSectionVersion.Create(Guid.NewGuid(), previous.RoadSectionId, 2, true,
            previous.Geometry, DateTimeOffset.UtcNow, "Updated road survey");
        db.Add(changed);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            BEGIN TRANSACTION;
            UPDATE dbo.CrewTaskRoutes SET GeometryVersion = 'g3' WHERE ProjectId={project} AND Id={secondId};
            UPDATE dbo.CrewTaskRouteSections SET RoadSectionVersionId={changed.Id}
                WHERE ProjectId={project} AND RouteId={secondId} AND Ordinal=0;
            COMMIT;
            """);
        var updated = await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, secondId));
        Assert.Equal("g3", updated.GetProperty("geometryVersion").GetString());
        Assert.Equal(changed.Id, updated.GetProperty("sections")[0].GetProperty("roadSectionVersionId").GetGuid());
        var original = await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, firstId));
        Assert.Equal(previous.Id, original.GetProperty("sections")[0].GetProperty("roadSectionVersionId").GetGuid());

        var supUser = await User(UserRoleCode.Supervisor);
        using var sup = await WebCookieTestClient.Login(factory, supUser.Email!);
        Assert.Equal(2, (await sup.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").GetArrayLength());
        using var crew = await WebCookieTestClient.Login(factory, (await User(UserRoleCode.RepairCrew)).Email!);
        await AssertProblem(crew, path, HttpStatusCode.Forbidden, "access_forbidden");
        await AssertProblem(pm, $"/api/v1/projects/{otherProject}/routes", HttpStatusCode.Forbidden, "access_forbidden");
        using var anonymous = factory.CreateClient();
        await AssertProblem(anonymous, path, HttpStatusCode.Unauthorized, "unauthenticated");
        await AssertProblem(pm, path + "?cursor=invalid", HttpStatusCode.BadRequest, "bad_request");
        await AssertProblem(pm, path + "?limit=101", HttpStatusCode.BadRequest, "bad_request");
    }

    [Fact]
    public async Task ListsEligibleCrewAndOperatorsWithStablePaginationAndProjectAccess()
    {
        await using var db = sql.CreateDbContext();
        var (project, manager) = await SeedProject(db);
        var (otherProject, _) = await SeedProject(db);
        var route = Guid.NewGuid();
        var sections = await SeedSections(db, project);
        var crewA = await User(UserRoleCode.RepairCrew);
        var crewB = await User(UserRoleCode.RepairCrew);
        var operatorUser = await User(UserRoleCode.DroneOperator);
        var suspended = await User(UserRoleCode.RepairCrew, UserStatus.Suspended);
        var expired = await User(UserRoleCode.RepairCrew);
        var wrongProject = await User(UserRoleCode.RepairCrew);
        db.AddRange(Membership(project, crewA), Membership(project, crewB), Membership(project, operatorUser),
            Membership(project, suspended), Membership(project, expired, Since), Membership(otherProject, wrongProject));
        await db.SaveChangesAsync();
        await InstallSchema(db);
        await SeedRoute(db, project, route, "g1", sections);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var path = $"/api/v1/projects/{project}/assignees?routeId={route}";
        var first = await pm.GetFromJsonAsync<JsonElement>(path + "&role=CREW&limit=1");
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrEmpty(cursor));
        var next = await pm.GetFromJsonAsync<JsonElement>(path + "&role=CREW&limit=1&cursor=" + Uri.EscapeDataString(cursor));
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        var actual = first.GetProperty("items").EnumerateArray().Concat(next.GetProperty("items").EnumerateArray())
            .ToDictionary(row => row.GetProperty("userId").GetGuid(), row => row.GetProperty("displayName").GetString());
        Assert.Equal(2, actual.Count);
        Assert.Equal(crewA.DisplayName, actual[crewA.Id]);
        Assert.Equal(crewB.DisplayName, actual[crewB.Id]);
        var operators = await pm.GetFromJsonAsync<JsonElement>(path + "&role=OPERATOR");
        Assert.Equal(operatorUser.Id, Assert.Single(operators.GetProperty("items").EnumerateArray()).GetProperty("userId").GetGuid());
        await AssertProblem(pm, path + "&role=CREW&cursor=invalid", HttpStatusCode.BadRequest, "bad_request");
        await AssertProblem(pm, path + "&role=PM", HttpStatusCode.BadRequest, "bad_request");
        await AssertProblem(pm, path + "&role=CREW&limit=101", HttpStatusCode.BadRequest, "bad_request");
        await AssertProblem(pm, $"/api/v1/projects/{project}/assignees?routeId={sections[0].Id}&role=CREW", HttpStatusCode.NotFound, "not_found");
        var supUser = await User(UserRoleCode.Supervisor);
        using var sup = await WebCookieTestClient.Login(factory, supUser.Email!);
        await AssertProblem(sup, path + "&role=CREW", HttpStatusCode.Forbidden, "access_forbidden");
    }

    private async Task<(Guid Project, ApplicationUser Manager)> SeedProject(RoadGuardDbContext db)
    {
        var pm = await User(UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Route fixture", null, null, null, null, DateTimeOffset.UtcNow);
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, Since));
        await db.SaveChangesAsync();
        return (project.Id, pm);
    }

    private Task<ApplicationUser> User(UserRoleCode role, UserStatus status = UserStatus.Active) =>
        sql.CreateUserAsync($"b2-route-{Guid.NewGuid():N}", "Current1!", role, status);

    private static ProjectMember Membership(Guid project, ApplicationUser user, DateOnly? through = null) => new()
    {
        Id = Guid.NewGuid(), ProjectId = project, UserId = user.Id, RoleCode = user.RoleCode,
        Status = ProjectMemberStatus.Active, ValidFrom = Since, ValidTo = through
    };

    private static string RouteUrl(Guid project, Guid route) => $"/api/v1/projects/{project}/routes/{route}";

    private static async Task AssertProblem(HttpClient client, string url, HttpStatusCode status, string code)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, problem.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(problem.GetProperty("correlationId").GetString()));
    }
}
