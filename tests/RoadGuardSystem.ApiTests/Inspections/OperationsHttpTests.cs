using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class OperationsHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task WebOperationsSearchPagesAndPortfolioUseAuthorizedStoredFacts()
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
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, sharedRoute, "r4-operations", [(road.Id, version.Id)]);
        var finalRoute = Guid.NewGuid();
        var finalRoad = RoadSection.Create(Guid.NewGuid(), seed.Project, "OPS-Z", "Ngõ Cuối Trang");
        var finalVersion = RoadSectionVersion.Create(Guid.NewGuid(), finalRoad.Id, 1, true,
            new LineString([new(500000, 1100000), new(500100, 1100000)]) { SRID = 32648 }, now, "Operations fixture");
        db.AddRange(finalRoad, finalVersion);
        await db.SaveChangesAsync();
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, finalRoute, "operations-final", [(finalRoad.Id, finalVersion.Id)]);

        var extra = Guid.NewGuid();
        var final = Guid.NewGuid();
        var pending = Guid.NewGuid();
        var accepted = Guid.NewGuid();
        var package = Guid.NewGuid();
        var revision = Guid.NewGuid();
        const string observationJson = """{"code":"Stored-observation"}""";
        const string repairJson = """{"code":"Stored-repair"}""";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTasks(Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                AssignmentId,CrewId,RevisionId,AssignedAt)
            SELECT {extra},ProjectId,{sharedRoute},'SURVEY','OFFERED',{now.AddHours(1)},CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                {Guid.NewGuid()},CrewId,RevisionId,AssignedAt FROM dbo.CrewTasks WHERE Id={seed.Task};
            INSERT dbo.CrewTasks(Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                AssignmentId,CrewId,RevisionId,AssignedAt)
            SELECT {final},ProjectId,{finalRoute},'SURVEY','OFFERED',{now.AddHours(2)},CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                {Guid.NewGuid()},CrewId,RevisionId,AssignedAt FROM dbo.CrewTasks WHERE Id={seed.Task};

            INSERT dbo.CrewTaskResults(Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,Kind,ResultJson,State,ReceivedAt)
            SELECT {pending},ProjectId,Id,AssignmentId,Round,{Guid.NewGuid()},{new string('a', 64)},{defect.Id},'OBSERVATION',
                {observationJson},'PENDING_PM',{now} FROM dbo.CrewTasks WHERE Id={seed.Task};
            INSERT dbo.CrewTaskResults(Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,Kind,ResultJson,State,ReceivedAt)
            SELECT {accepted},ProjectId,Id,AssignmentId,Round,{Guid.NewGuid()},{new string('b', 64)},{defect.Id},'FAST_TRACK',
                {repairJson},'ACCEPTED',{now.AddMinutes(1)} FROM dbo.CrewTasks WHERE Id={extra};

            INSERT dbo.NormalRepairPackages(Id,ProjectId,RouteId,TaskId,State,CreatedAt,ClosedAt,ClosedBy)
                VALUES({package},{seed.Project},{firstRoute},{seed.Task},'CLOSED',{now.AddHours(-1)},{now},{supervisor.Id});
            INSERT dbo.NormalRepairPlanRevisions(Id,PackageId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
                SELECT {revision},{package},'APPROVED',r.GeometryVersion,N'[]',t.CreatedBy,{now.AddHours(-1)}
                FROM dbo.CrewTaskRoutes r JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.RouteId=r.Id
                WHERE t.Id={seed.Task};
            INSERT dbo.NormalRepairPlanItems(RevisionId,PackageId,DefectId,RoadSectionVersionId,Method,CheckIds,Decision)
                VALUES({revision},{package},{defect.Id},{version.Id},N'Patch',N'["clean"]','PASS');
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={revision} WHERE Id={package};
            """);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        using var outsider = await WebCookieTestClient.Login(factory, foreign.ManagerEmail);
        using var sup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        var root = $"/api/v1/projects/{seed.Project}/operations";
        var page1 = await Read(pm, $"{root}/tasks?limit=2");
        Assert.Equal(new[] { seed.Task, extra }, Items(page1).Select(row => row.GetProperty("taskId").GetGuid()).ToArray());
        Assert.Equal("OVERDUE", Items(page1)[0].GetProperty("priority").GetString());
        var cursor = Uri.EscapeDataString(page1.GetProperty("nextCursor").GetString()!);
        var page2 = await Read(pm, $"{root}/tasks?limit=2&cursor={cursor}");
        Assert.Equal(final, Assert.Single(Items(page2)).GetProperty("taskId").GetGuid());
        Assert.Equal(page1.GetProperty("asOf").GetDateTimeOffset(), page2.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(final, Assert.Single(Items(await Read(pm, $"{root}/tasks?limit=2&search=ngo%20cuoi%20trang")))
            .GetProperty("taskId").GetGuid());
        await Read(pm, $"{root}/tasks?limit=2&search=changed&cursor={cursor}", HttpStatusCode.BadRequest);
        await Read(sup, $"{root}/tasks?limit=2&cursor={cursor}", HttpStatusCode.BadRequest);
        await Read(outsider, $"{root}/tasks?limit=2", HttpStatusCode.Forbidden);

        var locked = Items(await Read(pm, $"{root}/routes?locked=true&search=duong%20deo"));
        var shared = Assert.Single(locked.Where(row => row.GetProperty("routeId").GetGuid() == sharedRoute));
        var hold = Assert.Single(shared.GetProperty("holds").EnumerateArray());
        Assert.Equal(seed.Task, hold.GetProperty("taskId").GetGuid());
        Assert.Equal(road.Id, Assert.Single(hold.GetProperty("sharedRoadSectionIds").EnumerateArray()).GetGuid());

        var foundDefect = Assert.Single(Items(await Read(pm,
            $"{root}/defects?routeId={sharedRoute}&roadSectionId={road.Id}&severity=HIGH&search=mat%20duong%20dut")));
        Assert.Equal(defect.Id, foundDefect.GetProperty("defectId").GetGuid());
        Assert.Equal(106.7, foundDefect.GetProperty("coordinates")[0].GetDouble());

        var foundPackage = Assert.Single(Items(await Read(pm,
            $"{root}/packages?state=CLOSED&routeId={firstRoute}&fromM=20&toM=80&search={defect.Id}")));
        Assert.Equal(package, foundPackage.GetProperty("packageId").GetGuid());
        Assert.Equal(revision, foundPackage.GetProperty("planRevisionId").GetGuid());
        Assert.Equal(1, foundPackage.GetProperty("revision").GetInt32());

        var foundResult = Assert.Single(Items(await Read(pm, $"{root}/results?canReview=true")));
        Assert.Equal(pending, foundResult.GetProperty("resultId").GetGuid());
        Assert.Equal("PENDING_PM", foundResult.GetProperty("state").GetString());
        var visibleToSup = Assert.Single(Items(await Read(sup, $"{root}/results")));
        Assert.Equal(accepted, visibleToSup.GetProperty("resultId").GetGuid());
        Assert.False(visibleToSup.GetProperty("canReview").GetBoolean());

        var summary = await Read(pm, "/api/v1/projects/operations/summary");
        Assert.Equal(1, summary.GetProperty("totals").GetProperty("projects").GetInt64());
        Assert.Equal(3, summary.GetProperty("totals").GetProperty("openCrewTasks").GetInt64());
        Assert.Equal(0, summary.GetProperty("totals").GetProperty("openPackages").GetInt64());
        await Read(pm, $"/api/v1/projects/operations/summary?projectIds={foreign.Project}", HttpStatusCode.Forbidden);
        var range = $"from={Iso(now.AddHours(-2))}&to={Iso(now.AddHours(2))}";
        var schedule = Items(await Read(pm, $"/api/v1/projects/operations/schedule?{range}"));
        Assert.Equal(new[] { seed.Task, extra }, schedule.Select(row => row.GetProperty("targetId").GetGuid()).ToArray());
        Assert.Equal(schedule.Length, Items(await Read(pm, $"{root}/schedule?{range}")).Length);
        await Read(pm, "/api/v1/projects/operations/priorities");
        await Read(pm, $"{root}/schedule", HttpStatusCode.BadRequest);
        Assert.Empty(Items(await Read(pm, $"{root}/defects?segmentId={Guid.NewGuid()}")));
        var priorities = Items(await Read(pm, $"{root}/priorities"));
        Assert.Equal(seed.Task, priorities[0].GetProperty("targetId").GetGuid());
        Assert.Contains(priorities, row => row.GetProperty("id").GetGuid() == pending);

        await db.ProjectMembers.Where(row => row.ProjectId == seed.Project && row.RoleCode == UserRoleCode.ProjectManager)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ProjectMemberStatus.Ended));
        await Read(pm, $"{root}/tasks?limit=2&cursor={cursor}", HttpStatusCode.Forbidden);
    }

    private static Task<int> InstallSchemaAsync(RoadGuardDbContext db, string schema) =>
        db.Database.ExecuteSqlRawAsync(File.ReadAllText(CrewTaskRouteTestData.SchemaPath(schema)));

    private static string Iso(DateTimeOffset instant) => Uri.EscapeDataString(instant.ToString("O", CultureInfo.InvariantCulture));

    private static JsonElement[] Items(JsonElement page) => page.GetProperty("items").EnumerateArray().ToArray();

    private static async Task<JsonElement> Read(HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == expected, $"{url} expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
