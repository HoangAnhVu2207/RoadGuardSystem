using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Projects;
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
        Assert.Equal("ListRouteCandidates", paths.GetProperty("/api/v1/projects/{projectId}/route-candidates").GetProperty("get").GetProperty("operationId").GetString());
        Assert.Equal("CreateProjectRoute", paths.GetProperty(path).GetProperty("post").GetProperty("operationId").GetString());
        Assert.Equal("ReplaceProjectRoute", paths.GetProperty(path + "/{routeId}").GetProperty("put").GetProperty("operationId").GetString());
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

        await db.Users.Where(u => u.Id == crewA.Id).ExecuteUpdateAsync(update => update.SetProperty(u => u.DisplayName, "An"));
        await db.Users.Where(u => u.Id == crewB.Id || u.Id == wrongProject.Id)
            .ExecuteUpdateAsync(update => update.SetProperty(u => u.DisplayName, "Đặng Ẩn"));
        var namedPath = path + "&role=CREW&sort=name&limit=1";
        var named = await pm.GetFromJsonAsync<JsonElement>(namedPath);
        Assert.Equal(crewA.Id, named.GetProperty("items")[0].GetProperty("userId").GetGuid());
        var namedCursor = Uri.EscapeDataString(named.GetProperty("nextCursor").GetString()!);
        var secondNamed = await pm.GetFromJsonAsync<JsonElement>(namedPath + "&cursor=" + namedCursor);
        Assert.Equal(crewB.Id, secondNamed.GetProperty("items")[0].GetProperty("userId").GetGuid());
        var found = await pm.GetFromJsonAsync<JsonElement>(namedPath + "&search=dang%20an");
        Assert.Equal(crewB.Id, Assert.Single(found.GetProperty("items").EnumerateArray()).GetProperty("userId").GetGuid());
        var exact = await pm.GetFromJsonAsync<JsonElement>(namedPath + "&search=" + crewB.Id);
        Assert.Equal(crewB.Id, Assert.Single(exact.GetProperty("items").EnumerateArray()).GetProperty("userId").GetGuid());
        await AssertProblem(pm, namedPath + "&search=an&cursor=" + namedCursor, HttpStatusCode.BadRequest, "bad_request");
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

    [Fact]
    public async Task PublishingAutomaticallyMapsFullRouteWithExactReversedSeamAndWidthIntervals()
    {
        await using var db = sql.CreateDbContext();
        var (project, manager) = await SeedProject(db, 32648);
        await InstallSetupSchema(db);
        var first = await PublishSection(db, project, manager.Id, "A", [(500000, 1200000), (502600, 1200000)],
            [new(0, 2600, 3)]);
        var second = await PublishSection(db, project, manager.Id, "B", [(509000, 1200000), (503400, 1200000), (502600, 1200000)],
            [new(0, 5600, 5), new(5600, 6400, 4)], published: false);
        await AddWarranty(db, project, null, new(2030, 12, 20));
        await AddWarranty(db, project, second.SectionId, new(2030, 12, 18));

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var path = $"/api/v1/projects/{project}/routes";
        Assert.Empty((await pm.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray());
        var setPath = $"/api/v1/projects/{project}/road-sections/{second.SectionId}/versions/{second.VersionId}/segment-sets";
        using var set = await Write(pm, HttpMethod.Post, setPath, new { targetLengthMeters = 500d, remainderMode = "KEEP" },
            Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, set.StatusCode);
        var setId = (await set.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var published = await Write(pm, HttpMethod.Post, $"{setPath}/{setId}/publish",
            new { expectedPublishedSetId = (Guid?)null, reason = "Approved segmentation for the full route" },
            Guid.NewGuid().ToString(), set.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.OK, published.StatusCode);
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ProjectRouteRevisions WHERE ProjectId={project}
            """).SingleAsync());
        var route = Assert.Single((await pm.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray());
        var id = route.GetProperty("routeId").GetGuid();
        Assert.NotEqual(first.SectionId, id);
        var version = route.GetProperty("geometryVersion").GetString();
        Assert.InRange(version!.Length, 1, 128);
        using var response = await pm.GetAsync(RouteUrl(project, id));
        Assert.Equal($"\"{version}\"", response.Headers.ETag?.Tag);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(body.GetProperty("sourceCurrent").GetBoolean());
        var sections = body.GetProperty("sections");
        Assert.Equal(new[] { first.SectionId, second.SectionId, second.SectionId },
            sections.EnumerateArray().Select(row => row.GetProperty("sectionId").GetGuid()));
        Assert.Equal(new[] { 0d, 2600d, 3400d }, sections.EnumerateArray().Select(row => row.GetProperty("fromM").GetDouble()));
        Assert.Equal(new[] { 2600d, 3400d, 9000d }, sections.EnumerateArray().Select(row => row.GetProperty("toM").GetDouble()));
        Assert.Equal(new[] { 3d, 4d, 5d }, sections.EnumerateArray().Select(row => row.GetProperty("widthM").GetDouble()));
        Assert.Equal(new DateTimeOffset(2030, 12, 18, 17, 0, 0, TimeSpan.Zero),
            sections[2].GetProperty("warrantyEndsAt").GetDateTimeOffset());
        var line = body.GetProperty("centerline");
        Assert.Equal(4, line.GetArrayLength());
        Assert.Equal(105d, line[0][0].GetDouble(), 8);
        Assert.True(line[0][0].GetDouble() < line[1][0].GetDouble());
        Assert.True(line[1][0].GetDouble() < line[2][0].GetDouble());
        Assert.True(line[2][0].GetDouble() < line[3][0].GetDouble());
        Assert.Equal(id, Assert.Single((await pm.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray()).GetProperty("routeId").GetGuid());

        using var successor = await Write(pm, HttpMethod.Post, setPath, new { targetLengthMeters = 800d, remainderMode = "KEEP" },
            Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, successor.StatusCode);
        var successorId = (await successor.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        using var republished = await Write(pm, HttpMethod.Post, $"{setPath}/{successorId}/publish",
            new { expectedPublishedSetId = setId, reason = "Approved replacement segmentation" },
            Guid.NewGuid().ToString(), successor.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.OK, republished.StatusCode);

        using var staleResponse = await pm.GetAsync(RouteUrl(project, id));
        Assert.Equal(response.Headers.ETag?.Tag, staleResponse.Headers.ETag?.Tag);
        var stale = await staleResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.False(stale.GetProperty("sourceCurrent").GetBoolean());
        Assert.Equal(sections.GetRawText(), stale.GetProperty("sections").GetRawText());

        var pinnedFirst = new { roadSectionId = first.SectionId, roadSectionVersionId = first.VersionId, segmentSetId = first.SetId, reverseSection = false };
        var staleSecond = new { roadSectionId = second.SectionId, roadSectionVersionId = second.VersionId, segmentSetId = setId, reverseSection = true };
        using var rejected = await Write(pm, HttpMethod.Put, RouteUrl(project, id), new { sections = new[] { pinnedFirst, staleSecond } },
            Guid.NewGuid().ToString(), response.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        var problem = await rejected.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("route_source_changed", problem.GetProperty("code").GetString());
        Assert.Equal(1, problem.GetProperty("ordinal").GetInt32());

        var currentSecond = new { staleSecond.roadSectionId, staleSecond.roadSectionVersionId, segmentSetId = successorId, staleSecond.reverseSection };
        using var refreshed = await Write(pm, HttpMethod.Put, RouteUrl(project, id), new { sections = new[] { pinnedFirst, currentSecond } },
            Guid.NewGuid().ToString(), response.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.OK, refreshed.StatusCode);
        Assert.NotEqual(response.Headers.ETag?.Tag, refreshed.Headers.ETag?.Tag);
        Assert.True((await pm.GetFromJsonAsync<JsonElement>(RouteUrl(project, id))).GetProperty("sourceCurrent").GetBoolean());
    }

    [Fact]
    public async Task AmbiguousProjectNeedsPmSelectionAndPutKeepsRouteIdentityAndHistory()
    {
        await using var db = sql.CreateDbContext();
        var (project, manager) = await SeedProject(db, 32648);
        await InstallSetupSchema(db);
        await AddWarranty(db, project, null, new(2030, 12, 20));
        var a = await PublishSection(db, project, manager.Id, "A", [(500000, 1200000), (500100, 1200000)], [new(0, 100, 3)]);
        var b = await PublishSection(db, project, manager.Id, "B", [(500100, 1200000), (500200, 1200000)], [new(0, 100, 4)]);
        var c = await PublishSection(db, project, manager.Id, "C", [(500100, 1200000), (500100, 1200100)], [new(0, 100, 5)]);
        var gapped = await PublishSection(db, project, manager.Id, "G", [(500200.001, 1200000), (500300.001, 1200000)], [new(0, 100, 5)]);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var prefix = $"/api/v1/projects/{project}";
        var path = prefix + "/routes";
        Assert.Empty((await pm.GetFromJsonAsync<JsonElement>(path)).GetProperty("items").EnumerateArray());
        var candidates = await pm.GetFromJsonAsync<JsonElement>(prefix + "/route-candidates");
        Assert.Equal(4, candidates.GetProperty("items").GetArrayLength());
        var left = new { roadSectionId = a.SectionId, roadSectionVersionId = a.VersionId, segmentSetId = a.SetId, reverseSection = false };
        var right = new { roadSectionId = b.SectionId, roadSectionVersionId = b.VersionId, segmentSetId = b.SetId, reverseSection = false };
        var branch = new { roadSectionId = c.SectionId, roadSectionVersionId = c.VersionId, segmentSetId = c.SetId, reverseSection = false };
        var gap = new { roadSectionId = gapped.SectionId, roadSectionVersionId = gapped.VersionId, segmentSetId = gapped.SetId, reverseSection = false };
        var input = new { sections = new[] { left, right } };
        var changed = new { sections = new[] { left, branch } };
        foreach (var role in new[] { UserRoleCode.Supervisor, UserRoleCode.RepairCrew, UserRoleCode.DroneOperator })
        {
            using var other = await WebCookieTestClient.Login(factory, (await User(role)).Email!);
            Assert.Equal(HttpStatusCode.Forbidden, (await Write(other, HttpMethod.Post, path, input, Guid.NewGuid().ToString())).StatusCode);
        }
        using var discontinuous = await Write(pm, HttpMethod.Post, path, new { sections = new[] { right, gap } }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, discontinuous.StatusCode);
        Assert.Equal(1, (await discontinuous.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("ordinal").GetInt32());
        var key = Guid.NewGuid().ToString();
        using var created = await Write(pm, HttpMethod.Post, path, input, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var createdBody = await created.Content.ReadFromJsonAsync<JsonElement>();
        var id = createdBody.GetProperty("routeId").GetGuid();
        Assert.Equal(RouteUrl(project, id), created.Headers.Location?.OriginalString);
        var etag = created.Headers.ETag!.Tag;
        using var replay = await Write(pm, HttpMethod.Post, path, input, key);
        Assert.Equal(await created.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        Assert.Equal(etag, replay.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.Conflict, (await Write(pm, HttpMethod.Post, path, changed, key)).StatusCode);
        var reverse = new
        {
            sections = new[] {
            new { right.roadSectionId, right.roadSectionVersionId, right.segmentSetId, reverseSection = true },
            new { left.roadSectionId, left.roadSectionVersionId, left.segmentSetId, reverseSection = true }
        }
        };
        Assert.Equal(HttpStatusCode.Conflict, (await Write(pm, HttpMethod.Post, path, reverse, Guid.NewGuid().ToString())).StatusCode);
        var routePath = RouteUrl(project, id);
        Assert.Equal(HttpStatusCode.PreconditionFailed,
            (await Write(pm, HttpMethod.Put, routePath, changed, Guid.NewGuid().ToString(), "\"stale\"")).StatusCode);
        using var unchanged = await Write(pm, HttpMethod.Put, routePath, input, Guid.NewGuid().ToString(), etag);
        Assert.Equal(HttpStatusCode.OK, unchanged.StatusCode);
        Assert.Equal(etag, unchanged.Headers.ETag?.Tag);
        using var replaced = await Write(pm, HttpMethod.Put, routePath, changed, Guid.NewGuid().ToString(), etag);
        Assert.Equal(HttpStatusCode.OK, replaced.StatusCode);
        Assert.NotEqual(etag, replaced.Headers.ETag?.Tag);
        Assert.Equal(id, (await replaced.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("routeId").GetGuid());
        var detail = await pm.GetFromJsonAsync<JsonElement>(routePath);
        Assert.Equal(c.SectionId, detail.GetProperty("sections")[1].GetProperty("sectionId").GetGuid());
        Assert.Equal(2, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ProjectRouteRevisions WHERE ProjectId = {project} AND RouteId = {id}
            """).SingleAsync());
    }

    private static async Task<HttpResponseMessage> Write(HttpClient client, HttpMethod method, string path,
        object body, string key, string? etag = null)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await client.SendAsync(request);
    }

    private static async Task InstallSetupSchema(RoadGuardDbContext db)
    {
        await InstallSchema(db);
        var script = await File.ReadAllTextAsync(SchemaPath("RC4-ROUTE-SETUP.schema.sql"));
        await db.Database.ExecuteSqlRawAsync(script);
        await db.Database.ExecuteSqlRawAsync(script);
    }

    private static async Task<(Guid SectionId, Guid VersionId, Guid SetId)> PublishSection(RoadGuardDbContext db,
        Guid project, Guid pm, string code, (double X, double Y)[] vertices, WidthProfileItemFact[] widths, bool published = true)
    {
        var factory = new GeometryFactory(new PrecisionModel(), 32648);
        var geometry = factory.CreateLineString(vertices.Select(vertex => new Coordinate(vertex.X, vertex.Y)).ToArray());
        var road = RoadSection.Create(Guid.NewGuid(), project, code);
        var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true, geometry, DateTimeOffset.UtcNow, "Published fixture");
        var draft = RoadGeometryDraft.Create(project, road.Id, code, null, "{}", "[]", null, pm);
        var input = new GeometryDraftInputFact("COORDINATES", 32648, 0, "Fixture",
            vertices.Select(vertex => new GeometryPointFact(vertex.X, vertex.Y)).ToArray(),
            null, null, null, widths, 7);
        var metadata = RoadGeometryMetadata.Create(version.Id, draft.Id, JsonSerializer.Serialize(input), new string('a', 64), pm);
        var set = RoadSegmentSet.Create(Guid.NewGuid(), version.Id);
        var segment = RoadSegment.Create(Guid.NewGuid(), set.Id, version.Id, 1);
        segment.SetGeometry(0, geometry.Length, 0, geometry);
        db.AddRange(road, version, draft, metadata);
        if (published) db.AddRange(set, segment);
        await db.SaveChangesAsync();
        return (road.Id, version.Id, set.Id);
    }

    private static async Task AddWarranty(RoadGuardDbContext db, Guid project, Guid? section, DateOnly end)
    {
        db.Add(RoadGuardSystem.BusinessObjects.Warranties.Warranty.Create(Guid.NewGuid(), project, section, null, Since,
            Since, end, null, section.HasValue ? WarrantyScope.RoadSection : WarrantyScope.Project, null, null, WarrantyStatus.Active));
        await db.SaveChangesAsync();
    }

    private async Task<(Guid Project, ApplicationUser Manager)> SeedProject(RoadGuardDbContext db, int? srid = null)
    {
        var pm = await User(UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Route fixture", null, srid, null, null, DateTimeOffset.UtcNow);
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, Since));
        await db.SaveChangesAsync();
        return (project.Id, pm);
    }

    private Task<ApplicationUser> User(UserRoleCode role, UserStatus status = UserStatus.Active) =>
        sql.CreateUserAsync($"b2-route-{Guid.NewGuid():N}", "Current1!", role, status);

    private static ProjectMember Membership(Guid project, ApplicationUser user, DateOnly? through = null) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = project,
        UserId = user.Id,
        RoleCode = user.RoleCode,
        Status = ProjectMemberStatus.Active,
        ValidFrom = Since,
        ValidTo = through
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
