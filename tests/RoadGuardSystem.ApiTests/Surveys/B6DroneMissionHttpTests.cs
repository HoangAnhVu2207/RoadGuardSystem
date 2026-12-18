using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.API.Files;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Surveys;
using Xunit;
using static RoadGuardSystem.ApiTests.Infrastructure.CrewTaskRouteTestData;

namespace RoadGuardSystem.ApiTests.Surveys;

public sealed class B6DroneMissionHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task ConcurrentCodeAllocationRetriesCollisionAndKeepsProjectScope()
    {
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(SchemaPath("RC4-PM13-Codes.sql")));
        var schema = await File.ReadAllTextAsync(SchemaPath("RC4-PM13-CodesSix.sql"));
        var forced = schema.Replace("CONVERT(int,CRYPT_GEN_RANDOM(4)) & 1073741823",
            "CASE WHEN @attempt=1 THEN 0 ELSE CONVERT(int,CRYPT_GEN_RANDOM(4)) & 1073741823 END");
        Assert.NotEqual(schema, forced);
        await db.Database.ExecuteSqlRawAsync(forced);
        try
        {
            var project = Guid.NewGuid();
            var other = Guid.NewGuid();
            async Task<string?> Assign(Guid id, Guid scope)
            {
                await using var connection = sql.CreateDbContext();
                await using var tx = await connection.Database.BeginTransactionAsync();
                await connection.Database.ExecuteSqlInterpolatedAsync($"EXEC dbo.AssignDisplayCode 'TASK',{id},{scope}");
                await tx.CommitAsync();
                return await DisplayCodes.GetAsync(connection, "TASK", id, default);
            }
            var first = Guid.NewGuid();
            var second = Guid.NewGuid();
            var both = await Task.WhenAll(Assign(first, project), Assign(second, project));
            Assert.Contains("AAAAAA", both);
            Assert.NotEqual(both[0], both[1]);
            Assert.Equal(both[0], await Assign(first, project));
            var foreign = Guid.NewGuid();
            Assert.Equal("AAAAAA", await Assign(foreign, other));
            Assert.Equal(foreign, await DisplayCodes.FindAsync(db, "TASK", other, " aaaaaa ", default));
            Assert.Null(await DisplayCodes.FindAsync(db, "TASK", Guid.NewGuid(), "AAAAAA", default));
        }
        finally
        {
            await db.Database.ExecuteSqlRawAsync(schema);
        }
    }

    [Theory]
    [InlineData("valid", HttpStatusCode.Created)]
    [InlineData("gap", HttpStatusCode.UnprocessableEntity)]
    [InlineData("duplicate-position", HttpStatusCode.UnprocessableEntity)]
    [InlineData("unknown-position", HttpStatusCode.UnprocessableEntity)]
    [InlineData("partial-overlap", HttpStatusCode.UnprocessableEntity)]
    [InlineData("oversize", HttpStatusCode.UnprocessableEntity)]
    [InlineData("unbound-centerline", HttpStatusCode.UnprocessableEntity)]
    public async Task MissionPositionsRequireSeparateVideoSlotsWithoutRouteStrips(string scenario, HttpStatusCode expected)
    {
        await using var db = sql.CreateDbContext();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var pm = await sql.CreateUserAsync($"b6-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var op = await sql.CreateUserAsync($"b6-op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "4 km", null, 32648, null, null, DateTimeOffset.UtcNow);
        var since = new DateOnly(2000, 1, 1);
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "QA");
        db.AddRange(project, drone, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, since),
            new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                UserId = op.Id,
                RoleCode = op.RoleCode,
                Status = ProjectMemberStatus.Active,
                ValidFrom = since
            });
        await db.SaveChangesAsync();
        var routeId = Guid.NewGuid();
        var sections = await SeedPositionSections(db, project.Id);
        await InstallSchema(db);
        var line = scenario == "unbound-centerline"
            ? "[[105,10.75],[105,10.8826134721376],[105,10.8916575450938]]"
            : "[[105,10.8554812213847],[105,10.8826134721376],[105,10.8916575450938]]";
        await SeedRoute(db, project.Id, routeId, "g1", sections, line);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRouteSections
            SET FromM=CASE Ordinal WHEN 0 THEN 0 ELSE 3000 END, ToM=CASE Ordinal WHEN 0 THEN 3000 ELSE 4000 END
            WHERE ProjectId={project.Id} AND RouteId={routeId}
            """);
        await InstallB6Async(db, project.Id, routeId, sections, [0, 3000, 4000]);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(SchemaPath("RC4-PM13-Codes.sql")));
        var codesSql = await File.ReadAllTextAsync(SchemaPath("RC4-PM13-CodesSix.sql"));
        await db.Database.ExecuteSqlRawAsync(codesSql);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.DroneRouteStrips WHERE ProjectId={project.Id} AND RouteId={routeId}
            """);
        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        var collection = $"/api/v1/projects/{project.Id}/drone-missions";
        var boundary = scenario == "oversize" ? 3001 : 3000;
        var slots = new[]
        {
            new { legId = Guid.NewGuid(), fromM = 0, toM = boundary, stripId = "LEFT_LANE" },
            new { legId = Guid.NewGuid(), fromM = scenario == "partial-overlap" ? 1 : 0, toM = boundary,
                stripId = scenario == "duplicate-position" ? "LEFT_LANE" : "RIGHT_LANE" },
            new { legId = Guid.NewGuid(), fromM = scenario == "gap" ? 3001 : boundary, toM = 4000,
                stripId = scenario == "unknown-position" ? "ANYWHERE" : "CENTER" }
        };
        using var missingDue = await Post(web, collection, new
        {
            routeId,
            operatorId = op.Id,
            geometryVersion = "g1",
            legs = slots,
            verificationTargets = Array.Empty<object>()
        }, Guid.NewGuid(), csrf: true);
        Assert.Equal(HttpStatusCode.BadRequest, missingDue.StatusCode);
        var input = new
        {
            routeId,
            operatorId = op.Id,
            geometryVersion = "g1",
            legs = slots,
            dueAt = DateTimeOffset.UtcNow.AddDays(1),
            verificationTargets = Array.Empty<object>(),
            planMode = "MISSION_POSITIONS"
        };
        var key = Guid.NewGuid();
        using var response = await Post(web, collection, input, key, csrf: true);
        Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        if (expected != HttpStatusCode.Created)
        {
            Assert.Equal(scenario == "unbound-centerline" ? "route_projection_unavailable" : "invalid_scope",
                body.GetProperty("code").GetString());
            return;
        }
        Assert.Equal("MISSION_POSITIONS", body.GetProperty("planMode").GetString());
        Assert.Equal(input.dueAt, body.GetProperty("dueAt").GetDateTimeOffset());
        Assert.False(body.GetProperty("isLate").GetBoolean());
        Assert.True(body.GetProperty("assignedAt").GetDateTimeOffset() < input.dueAt);
        var id = body.GetProperty("missionId").GetGuid();
        using var replay = await Post(web, collection, input, key, csrf: true);
        Assert.Equal(id, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("missionId").GetGuid());
        using var mobile = await Bearer(factory, op.Email!);
        var detailPath = $"{collection}/{id}";
        await Accept(mobile, detailPath, drone.Id);
        var detail = await mobile.GetFromJsonAsync<JsonElement>(detailPath);
        Assert.Equal("MISSION_POSITIONS", detail.GetProperty("planMode").GetString());
        Assert.Equal(3, detail.GetProperty("legs").GetArrayLength());
        Assert.Equal(2, detail.GetProperty("legs").EnumerateArray().Select(x => x.GetProperty("fromM").GetInt32()).Distinct().Count());
        var file = await SeedVideo(db, project.Id, id, op.Id, "d");
        using var current = await mobile.GetAsync(detailPath);
        var attachment = new { videoFileId = file, geometryVersion = "g1" };
        using var sent = await Post(mobile, $"{detailPath}/legs/{slots[0].legId}/clips", attachment,
            Guid.NewGuid(), current.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
        var clipId = (await sent.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid();
        using var duplicate = await Post(mobile, $"{detailPath}/legs/{slots[1].legId}/clips", attachment,
            Guid.NewGuid(), sent.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var coverage = await mobile.GetFromJsonAsync<JsonElement>(detailPath + "/coverage");
        Assert.False(coverage.GetProperty("complete").GetBoolean());
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.DroneMissionClips SET State=N'GPS_GAP', Reason=N'GPS_GAP' WHERE Id={clipId}");
        var otherMission = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissions(Id,ProjectId,RouteId,OperatorId,State,Snapshot)
            SELECT {otherMission},ProjectId,RouteId,OperatorId,N'OFFERED',Snapshot FROM dbo.DroneMissions WHERE Id={id}
            """);
        var operations = $"/api/v1/projects/{project.Id}/operations/drone-missions";
        var pending = await web.GetFromJsonAsync<JsonElement>(operations + "?needsSupplement=true&sort=dueAtAsc");
        var supplement = Assert.Single(pending.GetProperty("items").EnumerateArray());
        Assert.Equal(slots[0].legId, Assert.Single(supplement.GetProperty("supplementLegs").EnumerateArray()).GetProperty("legId").GetGuid());
        var other = await web.GetFromJsonAsync<JsonElement>(operations + "?needsSupplement=false&sort=codeDesc");
        Assert.Equal(otherMission, Assert.Single(other.GetProperty("items").EnumerateArray()).GetProperty("missionId").GetGuid());
        Assert.Empty((await web.GetFromJsonAsync<JsonElement>(operations + "?aiState=COMPLETED")).GetProperty("items").EnumerateArray());
        foreach (var sort in new[] { "codeAsc", "codeDesc", "dueAtAsc", "dueAtDesc" })
        {
            var path = $"{operations}?sort={sort}&limit=1";
            var head = await web.GetFromJsonAsync<JsonElement>(path);
            var link = Uri.EscapeDataString(head.GetProperty("nextCursor").GetString()!);
            var tail = await web.GetFromJsonAsync<JsonElement>(path + "&cursor=" + link);
            Assert.NotEqual(head.GetProperty("items")[0].GetProperty("missionId").GetGuid(),
                tail.GetProperty("items")[0].GetProperty("missionId").GetGuid());
            Assert.Equal(HttpStatusCode.BadRequest, (await web.GetAsync(path + "&cursor=" + link + "&needsSupplement=true")).StatusCode);
        }
        var prioritized = await web.GetFromJsonAsync<JsonElement>(operations + "?limit=1");
        var urgent = Assert.Single(prioritized.GetProperty("items").EnumerateArray());
        Assert.Equal(id, urgent.GetProperty("missionId").GetGuid());
        Assert.True(urgent.GetProperty("needsSupplement").GetBoolean());
        var next = Uri.EscapeDataString(prioritized.GetProperty("nextCursor").GetString()!);
        var last = await web.GetFromJsonAsync<JsonElement>($"{operations}?limit=1&cursor={next}");
        Assert.Equal(otherMission, Assert.Single(last.GetProperty("items").EnumerateArray()).GetProperty("missionId").GetGuid());
        Assert.Equal(drone.Id, urgent.GetProperty("droneId").GetGuid());
        Assert.Equal(detail.GetProperty("droneName").GetString(), urgent.GetProperty("droneName").GetString());
        var code = body.GetProperty("missionCode").GetString()!;
        Assert.Matches("^[A-HJ-NP-Z2-9]{6}$", code);
        var route = await web.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{project.Id}/routes/{routeId}");
        var routeCode = route.GetProperty("routeCode").GetString();
        Assert.Matches("^[A-HJ-NP-Z2-9]{6}$", routeCode!);
        Assert.Equal(routeCode, detail.GetProperty("routeCode").GetString());
        Assert.Equal(routeCode, urgent.GetProperty("routeCode").GetString());
        var legCodes = detail.GetProperty("legs").EnumerateArray()
            .ToDictionary(l => l.GetProperty("legId").GetGuid(), l => l.GetProperty("legCode").GetString());
        Assert.Equal(3, legCodes.Values.Distinct().Count());
        Assert.All(legCodes.Values, value => Assert.Matches("^[A-HJ-NP-Z2-9]{6}$", value!));
        Assert.Equal(code, detail.GetProperty("missionCode").GetString());
        await db.Database.ExecuteSqlRawAsync(codesSql);
        var inbox = await mobile.GetFromJsonAsync<JsonElement>($"/api/v1/me/drone-missions?search={code.ToLowerInvariant()}&limit=1");
        Assert.Equal(code, Assert.Single(inbox.GetProperty("items").EnumerateArray()).GetProperty("missionCode").GetString());
        var item = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal(routeCode, item.GetProperty("routeCode").GetString());
        foreach (var slot in item.GetProperty("legs").EnumerateArray())
            Assert.Equal(legCodes[slot.GetProperty("legId").GetGuid()], slot.GetProperty("legCode").GetString());
        var byCode = await web.GetFromJsonAsync<JsonElement>($"{operations}?search=%20{code.ToLowerInvariant()}%20&limit=1");
        Assert.Equal(code, Assert.Single(byCode.GetProperty("items").EnumerateArray()).GetProperty("missionCode").GetString());
        var legacy = await web.GetFromJsonAsync<JsonElement>($"{collection}/{otherMission}");
        foreach (var field in new[] { "assignedAt", "dueAt", "acceptedAt", "firstSubmittedAt", "isLate" })
            Assert.Equal(JsonValueKind.Null, legacy.GetProperty(field).ValueKind);
        var exact = await web.GetFromJsonAsync<JsonElement>($"{operations}?search={otherMission:D}&limit=1");
        Assert.Equal(otherMission, Assert.Single(exact.GetProperty("items").EnumerateArray()).GetProperty("missionId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await mobile.GetAsync(operations)).StatusCode);
    }

    private static async Task<(Guid Id, Guid VersionId)[]> SeedPositionSections(RoadGuardDbContext db, Guid project)
    {
        var factory = new NetTopologySuite.Geometries.GeometryFactory(new(), 32648);
        double[][] northings = [[1200000, 1203000], [1204000, 1203000]];
        var sections = new (Guid Id, Guid VersionId)[northings.Length];
        for (var index = 0; index < northings.Length; index++)
        {
            var road = RoadSection.Create(Guid.NewGuid(), project, Guid.NewGuid().ToString("N"));
            var line = factory.CreateLineString(northings[index]
                .Select(northing => new NetTopologySuite.Geometries.Coordinate(500000, northing)).ToArray());
            var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true, line, DateTimeOffset.UtcNow, "Mission positions");
            db.AddRange(road, version);
            sections[index] = (road.Id, version.Id);
        }
        await db.SaveChangesAsync();
        return sections;
    }

    [Fact]
    public async Task NineKilometresKeepWidthBreaksAndAllowSelectingTheTwentySixthDrone()
    {
        await using var db = sql.CreateDbContext();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var seed = await OfferNineKm(db, factory);
        using var mobile = await Bearer(factory, seed.Operator.Email!);
        var models = Enumerable.Range(1, 26).Select(_ => DroneDevice.Create(Guid.NewGuid(),
            Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "Same model")).ToArray();
        db.AddRange(models);
        await db.SaveChangesAsync();
        var path = seed.Detail + "/eligible-drones?limit=25";
        var first = await mobile.GetFromJsonAsync<JsonElement>(path);
        var page = first.GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(25, page.Length);
        var second = await mobile.GetFromJsonAsync<JsonElement>(path + "&cursor=" + first.GetProperty("nextCursor").GetString());
        var next = second.GetProperty("items")[0];
        var cards = page.Append(next).ToArray();
        Assert.Equal(26, cards.Select(d => d.GetProperty("droneId").GetGuid()).Distinct().Count());
        Assert.Equal(26, cards.Select(d => d.GetProperty("displayName").GetString()).Distinct().Count());
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.DroneMissions SET DueAt=DATEADD(hour,-1,AssignedAt),AssignedAt=DATEADD(hour,-2,AssignedAt) WHERE Id={seed.Mission}");
        await Accept(mobile, seed.Detail, next.GetProperty("droneId").GetGuid());
        var detail = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
        Assert.True(detail.GetProperty("isLate").GetBoolean());
        Assert.Equal(next.GetProperty("displayName").GetString(), detail.GetProperty("droneName").GetString());
        Assert.True(detail.GetProperty("acceptedAt").GetDateTimeOffset() > detail.GetProperty("dueAt").GetDateTimeOffset());
        var route = detail.GetProperty("route");
        Assert.Equal(2, route.GetProperty("centerline").GetArrayLength());
        Assert.Equal(new[] { (0, 2600, 3), (2600, 3400, 4), (3400, 9000, 5) },
            route.GetProperty("sections").EnumerateArray().Select(s => (s.GetProperty("fromM").GetInt32(),
                s.GetProperty("toM").GetInt32(), s.GetProperty("widthM").GetInt32())));
        Assert.Equal(new[] { (0, 3000), (3000, 6000), (6000, 9000) },
            detail.GetProperty("legs").EnumerateArray().Select(l => (l.GetProperty("fromM").GetInt32(), l.GetProperty("toM").GetInt32())));
        foreach (var leg in detail.GetProperty("legs").EnumerateArray())
        {
            using var current = await mobile.GetAsync(seed.Detail);
            var file = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, (leg.GetProperty("toM").GetInt32() / 3000).ToString());
            var url = $"{seed.Detail}/legs/{leg.GetProperty("legId").GetGuid()}/clips";
            var key = Guid.NewGuid();
            var payload = new { videoFileId = file, geometryVersion = "g1" };
            using var attached = await Post(mobile, url, payload, key, current.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.Accepted, attached.StatusCode);
            var beforeRetry = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
            Assert.Equal(leg.GetProperty("toM").GetInt32() == 9000 ? JsonValueKind.String : JsonValueKind.Null,
                beforeRetry.GetProperty("firstSubmittedAt").ValueKind);
            using var retry = await Post(mobile, url, payload, key, current.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
            var afterRetry = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
            Assert.Equal(beforeRetry.GetProperty("firstSubmittedAt").GetRawText(), afterRetry.GetProperty("firstSubmittedAt").GetRawText());
        }
        var submitted = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
        Assert.True(submitted.GetProperty("isLate").GetBoolean());
        var coverage = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail + "/coverage");
        Assert.Equal(3, coverage.GetProperty("legs").GetArrayLength());
        Assert.False(coverage.GetProperty("complete").GetBoolean());
        var worker = new DroneClipSource(db);
        for (var i = 0; i < 3; i++)
        {
            var job = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1), default));
            var leg = detail.GetProperty("legs").EnumerateArray().Single(l => l.GetProperty("legId").GetGuid() == job.LegId);
            Assert.True(await worker.CompleteAsync(job, new("PASSED", null,
                [new(leg.GetProperty("fromM").GetDecimal(), leg.GetProperty("toM").GetDecimal())]), DateTimeOffset.UtcNow, default));
        }
        using var web = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        using var dashboard = await web.GetAsync(seed.Detail);
        var summary = await dashboard.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("g1", summary.GetProperty("route").GetProperty("geometryVersion").GetString());
        Assert.Equal(2, summary.GetProperty("route").GetProperty("centerline").GetArrayLength());
        Assert.Equal(3, summary.GetProperty("route").GetProperty("sections").GetArrayLength());
        Assert.Equal(submitted.GetProperty("firstSubmittedAt").GetDateTimeOffset(), summary.GetProperty("firstSubmittedAt").GetDateTimeOffset());
        Assert.Equal(9000m, summary.GetProperty("roadCoveredM").GetDecimal());
        Assert.False(summary.GetProperty("complete").GetBoolean());
        using var confirmed = await Post(web, seed.Detail + "/strip-confirmations", new { reviewIds = ReviewIds(summary) },
            Guid.NewGuid(), dashboard.Headers.ETag!.Tag, csrf: true);
        confirmed.EnsureSuccessStatusCode();
        Assert.True((await mobile.GetFromJsonAsync<JsonElement>(seed.Detail + "/coverage")).GetProperty("complete").GetBoolean());
    }

    [Theory]
    [InlineData("sidecar")]
    [InlineData("new")]
    [InlineData("legacy")]
    [InlineData("published")]
    [InlineData("worker-error")]
    public async Task MissingGpsOnlyAllowsReplacingTheRequestedMp4(string scenario)
    {
        await using var db = sql.CreateDbContext();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var seed = await OfferNineKm(db, factory);
        using var mobile = await Bearer(factory, seed.Operator.Email!);
        using var web = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        await Accept(mobile, seed.Detail, seed.Drone);
        using var current = await mobile.GetAsync(seed.Detail);
        var video = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, "a");
        var path = $"{seed.Detail}/legs/{seed.Leg}/clips";
        if (scenario == "sidecar")
        {
            using var rejected = await Post(mobile, path, new
            {
                videoFileId = video,
                geometryVersion = "g1",
                telemetryFileId = Guid.NewGuid()
            }, Guid.NewGuid(), current.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, rejected.StatusCode);
            Assert.Equal("invalid_scope", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            return;
        }
        using var attached = await Post(mobile, path, new { videoFileId = video, geometryVersion = "g1" },
            Guid.NewGuid(), current.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Accepted, attached.StatusCode);
        var previous = (await attached.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid();
        var body = new { legIds = new[] { seed.Leg }, reason = "Choose an original MP4 with GPS" };
        if (scenario == "worker-error")
        {
            var worker = new DroneClipSource(db);
            var time = DateTimeOffset.UtcNow;
            for (var attempt = 1; attempt <= 3; attempt++, time = time.AddSeconds(31))
            {
                var job = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(time, TimeSpan.FromMinutes(1), default));
                Assert.Equal(previous, job.ClipId);
                Assert.True(await worker.CompleteAsync(job, new("SYSTEM_RETRY", "MEDIA_SOURCE_UNAVAILABLE", []), time, default));
                using var status = await mobile.GetAsync(seed.Detail + "/coverage");
                var state = Assert.Single((await status.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("legs").EnumerateArray());
                Assert.Equal(attempt == 3 ? "SYSTEM_ERROR" : "SYSTEM_RETRY", state.GetProperty("state").GetString());
                using var blocked = await Post(web, seed.Detail + "/supplements", body, Guid.NewGuid(), status.Headers.ETag!.Tag, csrf: true);
                Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
                Assert.Equal("source_not_ready", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            }
            return;
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneMissionClips SET State=N'SUPPLEMENT_REQUIRED', Reason=N'NO_SUBTITLE_STREAM' WHERE Id={previous}
            """);
        var coverage = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail + "/coverage");
        Assert.Equal("NO_SUBTITLE_STREAM", Assert.Single(coverage.GetProperty("legs").EnumerateArray()).GetProperty("reason").GetString());
        Assert.False(coverage.GetProperty("complete").GetBoolean());
        var key = Guid.NewGuid();
        using var requested = await Post(web, seed.Detail + "/supplements", body, key, attached.Headers.ETag!.Tag, csrf: true);
        Assert.Equal(HttpStatusCode.OK, requested.StatusCode);
        using var replay = await Post(web, seed.Detail + "/supplements", body, key, attached.Headers.ETag.Tag, csrf: true);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        if (scenario == "legacy")
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneSupplementRequests SET Action=N'REPLACE_TELEMETRY' WHERE MissionId={seed.Mission}
                """);
        var requestId = await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.DroneSupplementRequests WHERE MissionId={seed.Mission} AND IsOpen=1
            """).SingleAsync();
        using var open = await mobile.GetAsync(seed.Detail);
        var request = Assert.Single((await open.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supplements").EnumerateArray());
        Assert.Equal("REPLACE_VIDEO", request.GetProperty("action").GetString());
        Assert.Equal(previous, request.GetProperty("replacesClipId").GetGuid());
        Assert.Equal(body.reason, request.GetProperty("reason").GetString());
        var version = open.Headers.ETag!.Tag;
        var sameContent = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, "a");
        using var duplicate = await Post(mobile, path, new { videoFileId = sameContent, geometryVersion = "g1", replacesClipId = previous },
            Guid.NewGuid(), version);
        Assert.Equal(HttpStatusCode.Conflict, duplicate.StatusCode);
        var replacement = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, "b");
        var replace = new { videoFileId = replacement, geometryVersion = "g1", replacesClipId = previous };
        var replaceKey = Guid.NewGuid();
        if (scenario == "published")
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                IF OBJECT_ID(N'dbo.AiMissionFrames', N'U') IS NULL CREATE TABLE dbo.AiMissionFrames(MissionId uniqueidentifier NOT NULL);
                INSERT dbo.AiMissionFrames(MissionId) VALUES({seed.Mission});
                """);
            using var denied = await Post(mobile, path, replace, replaceKey, version);
            Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
            Assert.Equal("source_conflict", (await denied.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Single((await mobile.GetFromJsonAsync<JsonElement>(seed.Detail)).GetProperty("supplements").EnumerateArray());
            return;
        }
        using var saved = await Post(mobile, path, replace, replaceKey, version);
        Assert.Equal(HttpStatusCode.Accepted, saved.StatusCode);
        using var retried = await Post(mobile, path, replace, replaceKey, version);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        Assert.Equal((await saved.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid(),
            (await retried.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid());
        Assert.Equal(requestId, await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.DroneSupplementRequests WHERE MissionId={seed.Mission} AND IsOpen=0
            """).SingleAsync());
        Assert.Empty((await mobile.GetFromJsonAsync<JsonElement>(seed.Detail)).GetProperty("supplements").EnumerateArray());
        Assert.Equal(scenario == "legacy" ? "REPLACE_TELEMETRY" : "REPLACE_VIDEO", await db.Database.SqlQuery<string>($"""
            SELECT Action AS [Value] FROM dbo.DroneSupplementRequests WHERE Id={requestId}
            """).SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET State=N'GPS_GAP' WHERE MissionId={seed.Mission} AND IsCurrent=1");
    }

    internal sealed record MissionSeed(Guid Project, Guid Mission, string Detail, ApplicationUser Manager,
        ApplicationUser Operator, Guid Drone, Guid Leg);

    [Fact]
    public async Task OperatorPreviewRequiresVerifiedCurrentClipEvenWhenCached()
    {
        var root = Directory.CreateTempSubdirectory("b61-preview-");
        try
        {
            var store = new VideoPreviewStore(root.FullName);
            await using var db = sql.CreateDbContext();
            await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
                configureTestServices: services => services.AddSingleton(store));
            var seed = await OfferNineKm(db, factory);
            using var mobile = await Bearer(factory, seed.Operator.Email!);
            using var web = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
            await Accept(mobile, seed.Detail, seed.Drone);
            using var current = await mobile.GetAsync(seed.Detail);
            var file = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, "a");
            var hash = new string('a', 64);
            var url = $"/api/v1/files/{file}/preview";
            var sources = new VideoPreviewSources(db);
            Assert.False(await sources.ExistsAsync(file, hash, default));
            using var sent = await Post(mobile, $"{seed.Detail}/legs/{seed.Leg}/clips",
                new { videoFileId = file, geometryVersion = "g1" }, Guid.NewGuid(), current.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.Accepted, sent.StatusCode);
            Assert.True(await sources.ExistsAsync(file, hash, default));
            Assert.False(await sources.ExistsAsync(file, new string('b', 64), default));
            Assert.Contains(await sources.PageAsync(0, 1000, default), item => item.Id == file);
            var detail = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
            Assert.Equal(file, detail.GetProperty("clips")[0].GetProperty("videoFileId").GetGuid());
            var status = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail + "/coverage");
            Assert.False(status.GetProperty("legs")[0].TryGetProperty("videoFileId", out _));
            async Task<string?> State() => (await mobile.GetFromJsonAsync<JsonElement>(url)).GetProperty("status").GetString();
            Assert.Equal("PENDING", await State());
            Assert.Equal(HttpStatusCode.Conflict, (await mobile.GetAsync(url + "/content")).StatusCode);
            using (var attempt = store.TryStart(file, hash))
            {
                Assert.Equal("PROCESSING", await State());
                attempt!.Fail("preview_failed");
            }
            Assert.Equal("FAILED", await State());
            Assert.Equal(HttpStatusCode.Forbidden, (await mobile.PostAsync(url + "/retry", null)).StatusCode);
            store.Retry(file, hash);
            using (var lease = store.TryStart(file, hash))
            {
                await File.WriteAllTextAsync(lease!.Output, "preview");
                lease.Publish(1000, new string('b', 64));
            }
            Assert.Equal("READY", await State());
            foreach (var client in new[] { mobile, web })
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, url + "/content");
                request.Headers.Range = new RangeHeaderValue(1, 3);
                using var range = await client.SendAsync(request);
                Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
                Assert.Equal("rev", await range.Content.ReadAsStringAsync());
            }
            var other = await sql.CreateUserAsync($"b61op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
            using var outsider = await Bearer(factory, other.Email!);
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(url + "/content")).StatusCode);
            var otherPm = await sql.CreateUserAsync($"b61pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
            using var outsideWeb = await WebCookieTestClient.Login(factory, otherPm.Email!);
            Assert.Equal(HttpStatusCode.Forbidden, (await outsideWeb.GetAsync(url)).StatusCode);
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET VideoSha256={new string('c', 64)} WHERE VideoFileId={file}");
            Assert.Equal("ABSENT", await State());
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET VideoSha256={hash}, State=N'SUPPLEMENT_REQUIRED' WHERE VideoFileId={file}");
            using var fresh = await web.GetAsync(seed.Detail);
            using var retired = await Post(web, seed.Detail + "/supplements", new { legIds = new[] { seed.Leg }, reason = "GPS" },
                Guid.NewGuid(), fresh.Headers.ETag!.Tag, csrf: true);
            Assert.Equal(HttpStatusCode.OK, retired.StatusCode);
            var stale = await mobile.GetFromJsonAsync<JsonElement>(seed.Detail);
            Assert.Equal(JsonValueKind.Null, stale.GetProperty("clips")[0].GetProperty("videoFileId").ValueKind);
            Assert.Equal("ABSENT", await State());
            Assert.Equal(HttpStatusCode.Conflict, (await mobile.GetAsync(url + "/content")).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(url + "/content")).StatusCode);
            Assert.DoesNotContain(await sources.PageAsync(0, 1000, default), item => item.Id == file);
        }
        finally { root.Delete(true); }
    }

    internal async Task<MissionSeed> OfferNineKm(RoadGuardDbContext db, AuthenticationWebApplicationFactory factory)
    {
        var pm = await sql.CreateUserAsync($"b6pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var op = await sql.CreateUserAsync($"b6op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "B6", null, 32648, null, null, DateTimeOffset.UtcNow);
        var since = new DateOnly(2000, 1, 1);
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "Same model");
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, since), drone,
            new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                UserId = op.Id,
                RoleCode = op.RoleCode,
                Status = ProjectMemberStatus.Active,
                ValidFrom = since
            });
        await db.SaveChangesAsync();
        var route = Guid.NewGuid();
        var sections = (await SeedSections(db, project.Id)).Append((await SeedSections(db, project.Id))[0]).ToArray();
        await InstallSchema(db);
        await SeedRoute(db, project.Id, route, "g1", sections, "[[105,10.75],[105.082,10.75]]");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRouteSections SET FromM=CASE Ordinal WHEN 0 THEN 0 WHEN 1 THEN 2600 ELSE 3400 END,
              ToM=CASE Ordinal WHEN 0 THEN 2600 WHEN 1 THEN 3400 ELSE 9000 END, WidthM=3+Ordinal
              WHERE ProjectId={project.Id} AND RouteId={route}
            """);
        await InstallB6Async(db, project.Id, route, sections, [0, 2600, 3400, 9000]);
        await SeedRouteProjection(db, project.Id, route, 9000);
        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        var collection = $"/api/v1/projects/{project.Id}/drone-missions";
        var geometry = await web.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{project.Id}/routes/{route}");
        var strip = Assert.Single(geometry.GetProperty("requiredStrips").EnumerateArray().Select(s => s.GetProperty("stripId").GetString()).Distinct());
        var legs = new[] { 0, 3000, 6000 }.Select(fromM => new { legId = Guid.NewGuid(), fromM, toM = fromM + 3000, stripId = strip }).ToArray();
        using var created = await Post(web, collection, new
        {
            routeId = route,
            operatorId = op.Id,
            geometryVersion = "g1",
            legs,
            dueAt = DateTimeOffset.UtcNow.AddDays(1),
            verificationTargets = Array.Empty<object>()
        }, Guid.NewGuid(), csrf: true);
        Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("missionId").GetGuid();
        return new(project.Id, id, $"{collection}/{id}", pm, op, drone.Id, legs[0].legId);
    }

    internal static async Task Accept(HttpClient mobile, string detail, Guid droneId)
    {
        using var initial = await mobile.GetAsync(detail);
        using var accepted = await Post(mobile, detail + "/response", new { decision = "ACCEPT", droneId, reason = (string?)null },
            Guid.NewGuid(), initial.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var result = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(droneId, result.GetProperty("droneId").GetGuid());
        Assert.NotNull(result.GetProperty("acceptedAt").GetString());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MissionKeepsFourLegsAndAStableOperatorResponse(bool accept)
    {
        await using var db = sql.CreateDbContext();
        var pm = await sql.CreateUserAsync($"b6pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var op = await sql.CreateUserAsync($"b6op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var other = await sql.CreateUserAsync($"b6other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "B6", null, 32648, null, null, DateTimeOffset.UtcNow);
        var since = new DateOnly(2000, 1, 1);
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "B6 fixture");
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, since), drone);
        foreach (var user in new[] { op, other })
            db.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                UserId = user.Id,
                RoleCode = user.RoleCode,
                Status = ProjectMemberStatus.Active,
                ValidFrom = since
            });
        await db.SaveChangesAsync();
        var route = Guid.NewGuid();
        var sections = await SeedSections(db, project.Id);
        await InstallSchema(db);
        await SeedRoute(db, project.Id, route, "g1", sections);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRouteSections SET FromM=CASE WHEN Ordinal=0 THEN 0 ELSE 2600 END,
              ToM=CASE WHEN Ordinal=0 THEN 2600 ELSE 10000 END WHERE ProjectId={project.Id} AND RouteId={route}
            """);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        var collection = $"/api/v1/projects/{project.Id}/drone-missions";
        var ranges = new[] { (0, 3000), (3000, 6000), (6000, 9000), (9000, 10000) };
        var legs = ranges.Select(r => new { legId = Guid.NewGuid(), fromM = r.Item1, toM = r.Item2, stripId = "A" }).ToArray();
        var offer = new { routeId = route, operatorId = op.Id, geometryVersion = "g1", legs, dueAt = DateTimeOffset.UtcNow.AddDays(1), verificationTargets = Array.Empty<object>() };
        await InstallB6Async(db, project.Id, route, sections);
        var routeJson = await web.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{project.Id}/routes/{route}");
        Assert.Equal(2, routeJson.GetProperty("requiredStrips").GetArrayLength());
        var key = Guid.NewGuid();
        using var missingProjection = await Post(web, collection, offer, key, csrf: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingProjection.StatusCode);
        Assert.Equal("route_projection_unavailable", (await missingProjection.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await SeedRouteProjection(db, project.Id, route);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneRouteProjectionProfiles SET MaxMeasureStepM=1E40 WHERE ProjectId={project.Id} AND RouteId={route}
            """);
        using var invalidProjection = await Post(web, collection, offer, key, csrf: true);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidProjection.StatusCode);
        Assert.Equal("route_projection_unavailable", (await invalidProjection.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneRouteProjectionProfiles SET MaxMeasureStepM=120 WHERE ProjectId={project.Id} AND RouteId={route}
            """);
        using var created = await Post(web, collection, offer, key, csrf: true);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var offered = await created.Content.ReadFromJsonAsync<JsonElement>();
        var missionId = offered.GetProperty("missionId").GetGuid();
        Assert.Equal("OFFERED", offered.GetProperty("state").GetString());
        Assert.Equal(4, offered.GetProperty("legs").GetArrayLength());
        using var replay = await Post(web, collection, offer, key, csrf: true);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(missionId, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("missionId").GetGuid());
        var detail = $"{collection}/{missionId}";
        using var mobile = await Bearer(factory, op.Email!);
        using var outsider = await Bearer(factory, other.Email!);
        Assert.Equal(HttpStatusCode.NotFound, (await outsider.GetAsync(detail)).StatusCode);
        using var initial = await mobile.GetAsync(detail);
        initial.EnsureSuccessStatusCode();
        Assert.Equal(missionId, (await initial.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("uploadTargetId").GetGuid());
        var response = new
        {
            decision = accept ? "ACCEPT" : "DECLINE",
            droneId = accept ? (Guid?)drone.Id : null,
            reason = accept ? null : "Unable to fly"
        };
        using var responded = await Post(mobile, detail + "/response", response, Guid.NewGuid(), initial.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.OK, responded.StatusCode);
        using var restarted = await Bearer(factory, op.Email!);
        var listing = await restarted.GetFromJsonAsync<JsonElement>("/api/v1/me/drone-missions");
        Assert.Equal(accept ? "ACCEPTED" : "DECLINED", Assert.Single(listing.GetProperty("items").EnumerateArray()).GetProperty("state").GetString());
        var dashboard = await web.GetFromJsonAsync<JsonElement>(detail);
        var webList = await web.GetFromJsonAsync<JsonElement>(collection);
        var decision = await responded.Content.ReadFromJsonAsync<JsonElement>();
        foreach (var view in new[] { decision, dashboard, listing.GetProperty("items")[0], webList.GetProperty("items")[0] })
        {
            Assert.Equal(offer.dueAt, view.GetProperty("dueAt").GetDateTimeOffset());
            Assert.Equal(accept ? JsonValueKind.String : JsonValueKind.Null, view.GetProperty("acceptedAt").ValueKind);
            Assert.Equal(accept ? JsonValueKind.False : JsonValueKind.Null, view.GetProperty("isLate").ValueKind);
            Assert.Equal(decision.GetProperty("droneName").GetString(), view.GetProperty("droneName").GetString());
        }
        Assert.Equal(4, dashboard.GetProperty("missingLegIds").GetArrayLength());
        Assert.False(dashboard.GetProperty("complete").GetBoolean());
        if (!accept)
        {
            using var declined = await restarted.GetAsync(detail);
            using var blocked = await Post(restarted, $"{detail}/legs/{legs[0].legId}/clips",
                new { videoFileId = Guid.NewGuid(), geometryVersion = "g1" }, Guid.NewGuid(), declined.Headers.ETag?.Tag);
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
            return;
        }

        var firstKey = Guid.NewGuid();
        object? firstUpload = null;
        string? firstVersion = null;
        for (var i = 0; i < legs.Length; i++)
        {
            using var current = await mobile.GetAsync(detail);
            var file = await SeedVideo(db, project.Id, missionId, op.Id, (i + 1).ToString());
            var payload = new { videoFileId = file, geometryVersion = "g1" };
            var attachKey = i == 0 ? firstKey : Guid.NewGuid();
            using var attached = await Post(mobile, $"{detail}/legs/{legs[i].legId}/clips", payload, attachKey, current.Headers.ETag?.Tag);
            Assert.True(attached.StatusCode == HttpStatusCode.Accepted, await attached.Content.ReadAsStringAsync());
            var clip = (await attached.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid();
            if (i == 0)
            {
                firstUpload = payload;
                firstVersion = current.Headers.ETag?.Tag;
                using var wrongLeg = await Post(mobile, $"{detail}/legs/{legs[1].legId}/clips", payload, firstKey, firstVersion);
                Assert.Equal(HttpStatusCode.Conflict, wrongLeg.StatusCode);
            }
            var from = legs[i].fromM;
            var to = legs[i].toM;
            var flown = i == 2 ? $"[{{\"fromM\":{from},\"toM\":6200}},{{\"fromM\":6300,\"toM\":{to}}}]" :
                $"[{{\"fromM\":{from},\"toM\":{to}}}]";
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET State=N'PASSED',Flown={flown} WHERE Id={clip}");
        }
        using var retry = await Post(mobile, $"{detail}/legs/{legs[0].legId}/clips", firstUpload!, firstKey, firstVersion);
        Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.DroneMissions SET DueAt=FirstSubmittedAt WHERE Id={missionId}");
        using var incomplete = await web.GetAsync(detail);
        var incompleteBody = await incomplete.Content.ReadFromJsonAsync<JsonElement>();
        var firstSubmission = incompleteBody.GetProperty("firstSubmittedAt").GetDateTimeOffset();
        Assert.False(incompleteBody.GetProperty("isLate").GetBoolean());
        Assert.Equal(9900m, incompleteBody.GetProperty("roadCoveredM").GetDecimal());
        var supplementPayload = new { legIds = new[] { legs[2].legId }, reason = "Missing 100 m" };
        var supplementKey = Guid.NewGuid();
        using var noVersion = await Post(web, detail + "/supplements", supplementPayload, supplementKey, csrf: true);
        Assert.Equal(HttpStatusCode.PreconditionRequired, noVersion.StatusCode);
        using var staleVersion = await Post(web, detail + "/supplements", supplementPayload, supplementKey, created.Headers.ETag?.Tag, csrf: true);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleVersion.StatusCode);
        using var supplement = await Post(web, detail + "/supplements", supplementPayload, supplementKey, incomplete.Headers.ETag?.Tag, csrf: true);
        Assert.True(supplement.StatusCode == HttpStatusCode.OK, await supplement.Content.ReadAsStringAsync());
        var added = Assert.Single((await supplement.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supplementLegs").EnumerateArray());
        Assert.Equal(6200m, added.GetProperty("fromM").GetDecimal());
        Assert.Equal(6300m, added.GetProperty("toM").GetDecimal());
        using var supplementReplay = await Post(web, detail + "/supplements", supplementPayload, supplementKey, incomplete.Headers.ETag?.Tag, csrf: true);
        Assert.Equal(HttpStatusCode.OK, supplementReplay.StatusCode);
        var replayedLeg = Assert.Single((await supplementReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("supplementLegs").EnumerateArray());
        Assert.Equal(added.GetProperty("legId").GetGuid(), replayedLeg.GetProperty("legId").GetGuid());
        using var beforeWidth = await web.GetAsync(detail);
        var beforeWidthBody = await beforeWidth.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(9900m, beforeWidthBody.GetProperty("roadCoveredM").GetDecimal());
        var reviewIds = ReviewIds(beforeWidthBody);
        Assert.NotEmpty(reviewIds);
        using var operatorConfirm = await Post(mobile, detail + "/strip-confirmations", new { reviewIds }, Guid.NewGuid(), beforeWidth.Headers.ETag?.Tag);
        Assert.Equal(HttpStatusCode.Forbidden, operatorConfirm.StatusCode);
        using var width = await Post(web, detail + "/strip-confirmations", new { reviewIds }, Guid.NewGuid(), beforeWidth.Headers.ETag?.Tag, csrf: true);
        Assert.True(width.StatusCode == HttpStatusCode.OK, await width.Content.ReadAsStringAsync());
        Assert.False((await width.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("complete").GetBoolean());
        var progress = await mobile.GetFromJsonAsync<JsonElement>(detail + "/coverage");
        Assert.Equal(4, progress.GetProperty("legs").GetArrayLength());
        Assert.False(progress.GetProperty("complete").GetBoolean());

        var childLeg = added.GetProperty("legId").GetGuid();
        using var currentMission = await mobile.GetAsync(detail);
        var mobileDetail = await currentMission.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(5, mobileDetail.GetProperty("legs").GetArrayLength());
        Assert.Equal(childLeg, Assert.Single(mobileDetail.GetProperty("missingLegIds").EnumerateArray()).GetGuid());
        var childVideo = await SeedVideo(db, project.Id, missionId, op.Id, "5");
        using var attachedChild = await Post(mobile, $"{detail}/legs/{childLeg}/clips",
            new { videoFileId = childVideo, geometryVersion = "g1" }, Guid.NewGuid(), currentMission.Headers.ETag?.Tag);
        Assert.True(attachedChild.StatusCode == HttpStatusCode.Accepted, await attachedChild.Content.ReadAsStringAsync());
        var refreshed = await mobile.GetFromJsonAsync<JsonElement>(detail);
        Assert.Equal(firstSubmission, refreshed.GetProperty("firstSubmittedAt").GetDateTimeOffset());
        Assert.False(refreshed.GetProperty("isLate").GetBoolean());
        var childClip = (await attachedChild.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("clipId").GetGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET State=N'GPS_GAP',Reason=N'GPS_GAP' WHERE Id={childClip}");
        using var duplicateChild = await Post(web, detail + "/supplements", supplementPayload, Guid.NewGuid(), attachedChild.Headers.ETag?.Tag, csrf: true);
        Assert.Equal(HttpStatusCode.Conflict, duplicateChild.StatusCode);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET State=N'VALIDATING',Reason=NULL WHERE Id={childClip}");
        var worker = new DroneClipSource(db);
        var work = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1), default));
        Assert.Equal(childClip, work.ClipId);
        Assert.True(await worker.CompleteAsync(work, new("PASSED", null, [new DroneInterval(6200, 6300)]),
            DateTimeOffset.UtcNow, default));

        using var afterGps = await web.GetAsync(detail);
        var afterGpsBody = await afterGps.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(10000m, afterGpsBody.GetProperty("roadCoveredM").GetDecimal());
        Assert.Equal(9900m, afterGpsBody.GetProperty("roadWidthCoveredM").GetDecimal());
        Assert.False(afterGpsBody.GetProperty("complete").GetBoolean());
        var finalReviewIds = ReviewIds(afterGpsBody);
        Assert.Single(finalReviewIds);
        using var final = await Post(web, detail + "/strip-confirmations", new { reviewIds = finalReviewIds }, Guid.NewGuid(),
            afterGps.Headers.ETag?.Tag, csrf: true);
        Assert.True(final.StatusCode == HttpStatusCode.OK, await final.Content.ReadAsStringAsync());
        Assert.True((await final.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("complete").GetBoolean());
        var completed = await mobile.GetFromJsonAsync<JsonElement>(detail + "/coverage");
        Assert.True(completed.GetProperty("complete").GetBoolean());
        Assert.Equal(5, completed.GetProperty("legs").GetArrayLength());
    }

    private static Guid[] ReviewIds(JsonElement body) => body.GetProperty("pendingStripReviews").EnumerateArray()
        .Select(review => review.GetProperty("reviewId").GetGuid()).ToArray();

    private static async Task InstallB6Async(RoadGuardSystem.Repositories.RoadGuardDbContext db, Guid project, Guid route,
        (Guid Id, Guid VersionId)[] sections, decimal[]? breaks = null)
    {
        breaks ??= [0, 2600, 10000];
        var path = SchemaPath("RC4-BE-B6.schema.sql");
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(path));
        for (var i = 0; i < sections.Length; i++)
        {
            var from = breaks[i];
            var to = breaks[i + 1];
            var set = RoadSegmentSet.Create(Guid.NewGuid(), sections[i].VersionId);
            var segment = RoadSegment.Create(Guid.NewGuid(), set.Id, sections[i].VersionId, 1);
            var line = new NetTopologySuite.Geometries.GeometryFactory(new(), 32648)
                .CreateLineString([new(0, 0), new((double)(to - from), 0)]);
            segment.SetGeometry(0, (double)(to - from), 0, line);
            db.AddRange(set, segment);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneRouteStrips(ProjectId,RouteId,GeometryVersion,SectionId,StripId,FromM,ToM)
                VALUES({project},{route},{"g1"},{sections[i].Id},{"A"},{from},{to})
                """);
        }
    }

    private static Task<int> SeedRouteProjection(RoadGuardDbContext db, Guid project, Guid route, int length = 10000)
        => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneRouteMeasurePoints(ProjectId,RouteId,GeometryVersion,MeasureM,Longitude,Latitude)
            VALUES({project},{route},N'g1',0,105.00,10.75),({project},{route},N'g1',{length},105.09,10.75);
            INSERT dbo.DroneRouteProjectionProfiles(ProjectId,RouteId,GeometryVersion,MaxCrossTrackM,
                MaxSampleDistanceM,MaxMeasureStepM,BranchAmbiguityM)
            VALUES({project},{route},N'g1',10,100,120,1);
            """);

    internal static async Task<Guid> SeedVideo(RoadGuardDbContext db, Guid project, Guid mission, Guid actor, string marker)
    {
        var id = Guid.NewGuid();
        var key = $"uploads/{id:N}";
        var hash = string.Concat(Enumerable.Repeat(marker, 64));
        var now = DateTimeOffset.UtcNow;
        var session = UploadSession.Create(Guid.NewGuid(), id, actor, key, "SURVEY_VIDEO", "video/mp4", 1, hash, 1, now.AddHours(1));
        db.AddRange(StoredFile.Create(id, key, "drone.mp4", "video/mp4", 1, hash, actor, now, null),
            FileScope.Create(Guid.NewGuid(), id, project, mission, actor, "SURVEY_VIDEO", now), session);
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.UploadSessions SET Status={(byte)UploadSessionStatus.Verified} WHERE Id={session.Id}");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT dbo.DroneMissionUploadFiles(FileId,MissionId) VALUES({id},{mission})");
        return id;
    }

    internal static async Task<HttpClient> Bearer(AuthenticationWebApplicationFactory factory, string email)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        login.EnsureSuccessStatusCode();
        var payload = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", payload.GetProperty("accessToken").GetString());
        return client;
    }

    internal static Task<HttpResponseMessage> Post(HttpClient client, string path, object payload, Guid key,
        string? etag = null, bool csrf = false)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        if (csrf) Assert.True(client.DefaultRequestHeaders.Contains("X-CSRF-TOKEN"));
        return SendAndDispose(client, request);
    }

    private static async Task<HttpResponseMessage> SendAndDispose(HttpClient client, HttpRequestMessage request)
    {
        using (request) return await client.SendAsync(request);
    }
}
