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
