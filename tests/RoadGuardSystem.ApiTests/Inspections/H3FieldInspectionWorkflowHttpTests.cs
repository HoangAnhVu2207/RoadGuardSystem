using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetTopologySuite.Geometries;
using System.Security.Cryptography;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Storage;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;
using Xunit.Abstractions;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed partial class H3FieldInspectionWorkflowHttpTests(AuthenticationSqlServerFixture sql, ITestOutputHelper output)
{
    private sealed class WeeklyTestClock(DateTimeOffset now) : TimeProvider
    { public override DateTimeOffset GetUtcNow() => now; }

    [Fact]
    public async Task Reporter_cannot_create_operational_FIELD_task()
    {
        var reporter = await sql.CreateUserAsync($"field-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = AuthenticationSqlServerFixture.EmailFor(reporter.UserName!), password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{Guid.NewGuid()}/field-inspection-tasks")
        { Content = JsonContent.Create(new { defectId = Guid.NewGuid(), defectVersion = "version", sourceKind = "REPORTER", routeVersionId = Guid.NewGuid(), purpose = "PRE_MEASUREMENT", requiredMeasurementType = 1, measurementScope = "{}", assignedToUserId = Guid.NewGuid(), dueAt = DateTimeOffset.UtcNow.AddDays(1) }) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Forbidden, (await client.SendAsync(request)).StatusCode);
    }

    [Theory]
    [InlineData(32648, 32648, 105.9149000982043)]
    [InlineData(32649, 32649, 111.91490009820423)]
    [InlineData(32648, 3857, 105.9149000982043)]
    public async Task CrewGeometryReturnsDisplayLinesForSupportedSource(int srid, int segmentSrid, double longitude)
    {
        var pm = await sql.CreateUserAsync($"line-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"line-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"line-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"line-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id, srid, segmentSrid);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await Login(client, pm.UserName!);
        var root = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        using var created = await Post(client, root, new
        {
            defectId = scope.Defect,
            defectVersion = scope.Version,
            sourceKind = "REPORTER",
            routeVersionId = scope.Route,
            segmentSetId = scope.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 4,
            measurementScope = "{}",
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var path = root + "/" + (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid() + "/geometry";
        await Login(client, other.UserName!);
        using var forbidden = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await Login(client, crew.UserName!);
        var geometry = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(scope.Route, geometry.GetProperty("routeVersionId").GetGuid());
        Assert.Equal(scope.Set, geometry.GetProperty("segmentSetId").GetGuid());
        var route = geometry.GetProperty("route");
        var segment = Assert.Single(geometry.GetProperty("segments").EnumerateArray());
        Assert.Equal(srid, route.GetProperty("spatialSrid").GetInt32());
        Assert.Equal(segmentSrid, segment.GetProperty("spatialSrid").GetInt32());
        Assert.Equal("LINESTRING (600000 1200000, 600020 1200000)", segment.GetProperty("wkt").GetString());
        void CheckLine(JsonElement source)
        {
            var line = source.GetProperty("wgs84Geometry");
            Assert.Equal("LineString", line.GetProperty("type").GetString());
            var point = line.GetProperty("coordinates")[0];
            Assert.InRange(point[0].GetDouble(), longitude - 1e-7, longitude + 1e-7);
            Assert.InRange(point[1].GetDouble(), 10.854121291, 10.854121491);
        }
        CheckLine(route);
        if (srid == segmentSrid) CheckLine(segment);
        else Assert.Equal(JsonValueKind.Null, segment.GetProperty("wgs84Geometry").ValueKind);
    }

    [Fact]
    public async Task ProjectManagerReassignsStartedMeasurementAndFormerCrewGetsScopedProblem()
    {
        var pm = await sql.CreateUserAsync($"replace-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"replace-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var replacement = await sql.CreateUserAsync($"replace-next-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"replace-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await Seed(sql, pm.Id, crew.Id, replacement.Id, reporter.Id);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await Login(client, pm.UserName!);
        var root = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        using var created = await Post(client, root, new
        {
            defectId = scope.Defect,
            defectVersion = scope.Version,
            sourceKind = "REPORTER",
            routeVersionId = scope.Route,
            segmentSetId = scope.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 4,
            measurementScope = "{}",
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"{root}/{taskId}";
        await Login(client, replacement.UserName!);
        using var unrelated = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, unrelated.StatusCode);
        Assert.Equal("access_forbidden", (await unrelated.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await Login(client, crew.UserName!);
        using var accepted = await Post(client, path + "/accept", new { reason = "Accept task" }, version: await Version(client, path));
        Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);
        using var started = await Post(client, path + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow },
            version: await Version(client, path));
        Assert.Equal(HttpStatusCode.Created, started.StatusCode);
        var firstStartOriginId = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var before = await Version(client, path);
        await Login(client, pm.UserName!);
        using var reassigned = await Post(client, path + "/reassign",
            new { reason = "Replace assigned Crew", assignedToUserId = replacement.Id }, version: before);
        Assert.Equal(HttpStatusCode.Created, reassigned.StatusCode);
        Assert.NotEqual(before, reassigned.Headers.ETag!.Tag.Trim('"'));
        var task = await reassigned.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(taskId, task.GetProperty("id").GetGuid());
        Assert.Equal(firstStartOriginId, task.GetProperty("firstStartOriginId").GetGuid());
        await Login(client, crew.UserName!);
        using var former = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, former.StatusCode);
        Assert.Equal("application/problem+json", former.Content.Headers.ContentType?.MediaType);
        Assert.Equal("field_assignment_reassigned", (await former.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await Login(client, replacement.UserName!);
        var current = await client.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(replacement.Id, current.GetProperty("assignedToUserId").GetGuid());
        Assert.Equal(firstStartOriginId, current.GetProperty("firstStartOriginId").GetGuid());
    }

    [Fact]
    public async Task AssignedCrewReadsOnlyStoredDefectPointWithoutNeedingSegmentSet()
    {
        var pm = await sql.CreateUserAsync($"marker-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"marker-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"marker-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"marker-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await Login(client, pm.UserName!);
        var root = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        using var created = await Post(client, root, new
        {
            defectId = scope.Defect,
            defectVersion = scope.Version,
            sourceKind = "REPORTER",
            routeVersionId = scope.Route,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 4,
            measurementScope = "{}",
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var path = root + "/" + (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await Login(client, other.UserName!);
        using var forbidden = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        await Login(client, crew.UserName!);
        await using var db = sql.CreateDbContext();
        async Task SetPoint(int srid, double x, double y) =>
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Defects SET Geometry=geometry::Point({x},{y},{srid}) WHERE Id={scope.Defect}");
        async Task<JsonElement> ReadTarget() =>
            (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("defectTarget");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Defects SET Geometry=NULL WHERE Id={scope.Defect}");
        Assert.Equal(JsonValueKind.Null, (await ReadTarget()).ValueKind);
        await SetPoint(3857, 600000, 1200000);
        Assert.Equal(JsonValueKind.Null, (await ReadTarget()).ValueKind);
        await SetPoint(4326, 106.25, 10.75);
        var stored = await ReadTarget();
        Assert.Equal(106.25, stored.GetProperty("longitude").GetDouble());
        Assert.Equal(10.75, stored.GetProperty("latitude").GetDouble());
        await SetPoint(32648, 600000, 1200000);
        var projected = await ReadTarget();
        Assert.InRange(projected.GetProperty("longitude").GetDouble(), 105.9149000, 105.9149002);
        Assert.InRange(projected.GetProperty("latitude").GetDouble(), 10.85412129, 10.85412150);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Actual_FIELD_wire_unknown_intake_task_upload_supplement_and_current_authority_are_scoped(bool genericDownload)
    {
        var pm = await sql.CreateUserAsync($"field-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"field-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"field-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"field-source-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        var storage = new PhotoStorage();
        using var logs = new InMemoryLogProvider();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, loggerProvider: logs, configureTestServices: services =>
        {
            // This journey invokes calendar/clock dispatch explicitly below using controlled times.
            // Keep the hosted scheduler from racing those same SQL transitions.
            foreach (var worker in services.Where(item => item.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                         item.ImplementationType == typeof(RoadGuardSystem.API.Workers.H6NotificationWorker)).ToArray())
                services.Remove(worker);
            services.PostConfigure<RoadGuardSystem.API.Authentication.AuthRateLimitOptions>(options => options.Enabled = false);
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage>(storage);
        });
        using var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") }); await Login(client, pm.UserName!);
        var root = $"/api/v1/projects/{scope.Project}/field-inspection-tasks";
        var body = new { defectId = scope.Defect, defectVersion = scope.Version, surveyId = (Guid?)null, sourceKind = "REPORTER", routeVersionId = scope.Route, segmentSetId = scope.Set, purpose = "PRE_MEASUREMENT", requiredMeasurementType = 4, measurementScope = "{}", instructions = "measure only", assignedToUserId = crew.Id, dueAt = DateTimeOffset.UtcNow.AddDays(1) };
        var key = Guid.NewGuid().ToString(); var response = await Post(client, root, body, key); Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var task = await response.Content.ReadFromJsonAsync<JsonElement>(); var id = task.GetProperty("id").GetGuid(); var path = root + "/" + id;
        Guid roadSection;
        await using (var geometryDb = sql.CreateDbContext())
            roadSection = (await geometryDb.RoadSectionVersions.AsNoTracking().SingleAsync(row => row.Id == scope.Route)).RoadSectionId;
        var replacementLength = Math.Sqrt(401d);
        var draftResponse = await Post(client, $"/api/v1/projects/{scope.Project}/road-sections/{roadSection}/geometry-drafts",
            new
            {
                sourceKind = "COORDINATES",
                sourceCrs = 32648,
                stationOriginMeters = 0d,
                changeReason = "TEST_ONLY changed alignment",
                coordinates = new[] { new { x = 0d, y = 0d }, new { x = 20d, y = 1d } },
                widthProfile = new[] { new { fromOffsetMeters = 0d, toOffsetMeters = replacementLength, widthMeters = 7d } },
                surveyWidthMeters = 9d,
                roadCode = "TEST_ONLY_FIELD"
            });
        Assert.True(draftResponse.StatusCode == HttpStatusCode.Created, await draftResponse.Content.ReadAsStringAsync());
        var draftId = (await draftResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var impactSupervisor = await sql.CreateUserAsync($"impact-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await using (var memberDb = sql.CreateDbContext())
        {
            memberDb.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = scope.Project,
                UserId = impactSupervisor.Id,
                RoleCode = UserRoleCode.Supervisor,
                Status = ProjectMemberStatus.Active,
                ValidFrom = new(2000, 1, 1)
            });
            await memberDb.SaveChangesAsync();
        }
        using var geometrySubmission = await RoadGuardSystem.ApiTests.Projects.GeometrySubmissionHttpTests.Submit(client,
            $"/api/v1/projects/{scope.Project}/road-geometry-drafts/{draftId}", draftResponse.Headers.ETag!);
        await Login(client, impactSupervisor.UserName!);
        var confirmResponse = await Post(client, $"/api/v1/projects/{scope.Project}/road-geometry-drafts/{draftId}/confirm",
            new
            {
                expectedCurrentVersionId = scope.Route,
                effectiveFrom = DateTimeOffset.UtcNow,
                reason = "TEST_ONLY Supervisor confirms changed route"
            }, version: geometrySubmission.Headers.ETag!.Tag.Trim('"'));
        Assert.Equal(HttpStatusCode.Created, confirmResponse.StatusCode);
        var replacementRoute = (await confirmResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("routeVersionId").GetGuid();
        await Login(client, pm.UserName!);
        var impactResponse = await client.GetAsync($"/api/v1/projects/{scope.Project}/geometry-location-impacts?previousRouteVersionId={scope.Route}&newRouteVersionId={replacementRoute}");
        Assert.Equal(HttpStatusCode.OK, impactResponse.StatusCode);
        var impactId = (await impactResponse.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().Single().GetProperty("id").GetGuid();
        var impactDecision = await Post(client, path + "/location-impact-decisions",
            new { impactId, action = "CONTINUE", reason = "TEST_ONLY retain and verify original route pin" },
            version: task.GetProperty("version").GetString());
        Assert.Equal(HttpStatusCode.Created, impactDecision.StatusCode);
        var impactDecisionId = (await impactDecision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        output.WriteLine(JsonSerializer.Serialize(new
        {
            proof = "SWG-055",
            environment = "TEST_HOST_E2E",
            status = 201,
            actorId = pm.Id,
            role = "ProjectManager",
            projectId = scope.Project,
            taskId = id,
            previousRouteVersionId = scope.Route,
            newRouteVersionId = replacementRoute,
            impactId,
            impactDecisionId,
            request = new { impactId, action = "CONTINUE", reason = "TEST_ONLY retain and verify original route pin" }
        }));
        await using (var impactDb = sql.CreateDbContext())
        {
            var persisted = await impactDb.Set<GeometryLocationImpactDecision>().AsNoTracking().SingleAsync(row => row.Id == impactDecisionId);
            Assert.Equal(impactId, persisted.ImpactId); Assert.Equal(id, persisted.TaskId);
            Assert.Equal(scope.Route, (await impactDb.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == id)).RoadSectionVersionId);
        }
        Assert.Equal("MEASURE_ONLY", task.GetProperty("mode").GetString()); Assert.Equal(JsonValueKind.Null, task.GetProperty("surveyId").ValueKind); Assert.EndsWith(id.ToString(), response.Headers.Location!.ToString()); Assert.Equal("\"" + task.GetProperty("version").GetString() + "\"", response.Headers.ETag!.Tag);
        foreach (var invalidType in new object[] { 0, 7, 255, "DepressionDepth" })
        {
            var invalid = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(body))!.AsObject();
            invalid["requiredMeasurementType"] = JsonSerializer.SerializeToNode(invalidType);
            Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, root, invalid)).StatusCode);
        }
        var replay = await Post(client, root, body, key); Assert.Equal(HttpStatusCode.OK, replay.StatusCode); Assert.Equal(task.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        var malformed = new HttpRequestMessage(HttpMethod.Post, root) { Content = JsonContent.Create(body) }; malformed.Headers.Add("Idempotency-Key", new[] { "one", "two" }); Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(malformed)).StatusCode);
        await Login(client, other.UserName!); Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + "/geometry")).StatusCode);
        await Login(client, crew.UserName!); var geometry = await client.GetAsync(path + "/geometry"); Assert.Equal(HttpStatusCode.OK, geometry.StatusCode); Assert.Equal(scope.Set, (await geometry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("segmentSetId").GetGuid());
        Assert.Equal(HttpStatusCode.Created, (await Post(client, path + "/accept", new { reason = "accepted" }, version: await Version(client, path))).StatusCode);
        var started = await Post(client, path + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, version: await Version(client, path)); Assert.Equal(HttpStatusCode.Created, started.StatusCode); var start = (await started.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var intakeBody = new
        {
            originId = Guid.NewGuid(),
            startOriginId = start,
            measurements = new[]
            {
                new { sampleId = "area", type = "Area", value = (decimal?)null, state = "UNKNOWN", unknownReason = (string?)"obscured", dimension = "AREA", unit = "m²", longitude = (double?)null, latitude = (double?)null, locationReason = "GPS missing", instrument = "gauge", method = "area" },
                new { sampleId = "depth", type = "DepressionDepth", value = (decimal?)12.5m, state = "KNOWN", unknownReason = (string?)null, dimension = "LENGTH", unit = "mm", longitude = (double?)null, latitude = (double?)null, locationReason = "GPS missing", instrument = "gauge", method = "depth" },
                new { sampleId = "length", type = "DepressionLength", value = (decimal?)120m, state = "KNOWN", unknownReason = (string?)null, dimension = "LENGTH", unit = "cm", longitude = (double?)null, latitude = (double?)null, locationReason = "GPS missing", instrument = "tape", method = "length" },
                new { sampleId = "width", type = "DepressionWidth", value = (decimal?)0.8m, state = "KNOWN", unknownReason = (string?)null, dimension = "LENGTH", unit = "m", longitude = (double?)null, latitude = (double?)null, locationReason = "GPS missing", instrument = "tape", method = "width" }
            },
            evidence = new[] { new { captureOriginId = Guid.NewGuid(), fileId = (Guid?)null, purpose = "MEASUREMENT", checksumSha256 = PhotoStorage.Hash, mediaType = "image/jpeg", capturedAt = DateTimeOffset.UtcNow } },
            locationProof = new { kind = "UNKNOWN" },
            captureType = "MEASUREMENT"
        };
        var bad = new { originId = Guid.NewGuid(), startOriginId = start, measurements = new object?[] { null }, captureType = "MEASUREMENT" }; Assert.Equal(HttpStatusCode.BadRequest, (await Post(client, path + "/submissions", bad, version: await Version(client, path))).StatusCode);
        var intake = await Post(client, path + "/submissions", intakeBody, version: await Version(client, path)); Assert.Equal(HttpStatusCode.Created, intake.StatusCode); var first = await intake.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal("INCOMPLETE", first.GetProperty("readiness").GetString());
        var firstRead = await client.GetAsync(path + "/submissions/" + first.GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.OK, firstRead.StatusCode);
        var firstReadBody = await firstRead.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(new[] { "Area", "DepressionDepth", "DepressionLength", "DepressionWidth" },
            firstReadBody.GetProperty("measurements").EnumerateArray().Select(item => item.GetProperty("type").GetString()).OrderBy(value => value));
        Assert.Equal(new[] { "cm", "m", "m²", "mm" },
            firstReadBody.GetProperty("measurements").EnumerateArray().Select(item => item.GetProperty("unit").GetString()).OrderBy(value => value));
        await using (var measurementsDb = sql.CreateDbContext())
        {
            var submissionId = first.GetProperty("id").GetGuid();
            var sessionId = await measurementsDb.FieldInspectionSubmissions.AsNoTracking()
                .Where(item => item.Id == submissionId)
                .Select(item => item.SessionId)
                .SingleAsync();
            var stored = await measurementsDb.GroundTruthMeasurements.AsNoTracking()
                .Where(item => item.FieldInspectionSessionId == sessionId)
                .ToArrayAsync();
            Assert.Equal(4, stored.Length);
            Assert.Contains(stored, item => item.MeasurementType == MeasurementType.DepressionLength && item.Value == 120m && item.Unit == "cm");
            Assert.Contains(stored, item => item.MeasurementType == MeasurementType.DepressionWidth && item.Value == 0.8m && item.Unit == "m");
        }
        await Login(client, pm.UserName!); Assert.Equal(HttpStatusCode.Conflict, (await Post(client, path + "/reviews", new { submissionId = first.GetProperty("id").GetGuid(), decision = "CONFIRM", reason = "insufficient" }, version: await Version(client, path))).StatusCode);
        var supplement = await Post(client, path + "/reviews", new { submissionId = first.GetProperty("id").GetGuid(), decision = "SUPPLEMENT", reason = "need actual capture" }, version: await Version(client, path)); Assert.Equal(HttpStatusCode.Created, supplement.StatusCode); Assert.Equal("BUSINESS_ACK_REQUIRED", (await supplement.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("receiptActivation").GetString());
        var history = await client.GetFromJsonAsync<JsonElement>(path + "/history");
        var details = history.GetProperty("details");
        Assert.Contains(details.GetProperty("submissions").EnumerateArray(), x => x.GetProperty("id").GetGuid() == first.GetProperty("id").GetGuid());
        var reviewHistory = Assert.Single(details.GetProperty("reviews").EnumerateArray());
        Assert.Equal(first.GetProperty("id").GetGuid(), reviewHistory.GetProperty("submissionId").GetGuid());
        Assert.Equal("SUPPLEMENT", reviewHistory.GetProperty("decision").GetString());
        Assert.Equal("need actual capture", reviewHistory.GetProperty("reason").GetString());
        Guid receivingId;
        Guid weeklyDigestId;
        Guid weeklyClockId;
        await using (var weeklyDb = sql.CreateDbContext())
        {
            var actualReview = await weeklyDb.Set<DeadlineClock>().AsNoTracking().SingleAsync(c =>
                c.TargetId == id && c.Kind == DeadlineClockKind.ProjectManagerReview);
            weeklyClockId = actualReview.Id;
            var recovery = NotificationCalendarPolicy.NextWeeklyReview(actualReview.OriginAt).AddDays(14).AddMinutes(2);
            await new RoadGuardSystem.Repositories.Messaging.H6NotificationDispatchRepository(weeklyDb, new WeeklyTestClock(recovery))
                .ObserveCalendarAsync(Guid.NewGuid(), null, default);
            var digest = await weeklyDb.Set<WeeklyReviewDigest>().Include(d => d.Duties).SingleAsync(d => d.ProjectId == scope.Project);
            weeklyDigestId = digest.Id; Assert.Single(digest.Duties); Assert.Equal(actualReview.Id, digest.Duties.Single().ClockId);
        }
        var weeklyPath = $"/api/v1/projects/{scope.Project}/weekly-digests/{weeklyDigestId}";
        var weeklyResponse = await client.GetAsync(weeklyPath); Assert.Equal(HttpStatusCode.OK, weeklyResponse.StatusCode);
        var weeklyJson = await weeklyResponse.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(weeklyJson.GetProperty("pendingAtRecovery").EnumerateArray());
        Assert.Equal(3, weeklyJson.GetProperty("recoveryPeriods").GetArrayLength());
        output.WriteLine(JsonSerializer.Serialize(new
        {
            proof = "SWG-082",
            environment = "TEST_HOST_E2E",
            status = 200,
            actorId = pm.Id,
            role = "ProjectManager",
            projectId = scope.Project,
            digestId = weeklyDigestId,
            producer = "H6NotificationDispatchRepository.ObserveCalendarAsync",
            pendingDutyClockId = weeklyClockId,
            recoveryPeriods = 3,
            pendingAtRecovery = 1
        }));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/weekly-digests/{weeklyDigestId}")).StatusCode);
        await Login(client, crew.UserName!); Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(weeklyPath)).StatusCode);
        await Login(client, pm.UserName!);
        await using (var sourceDb = sql.CreateDbContext())
        {
            var receiving = await sourceDb.Set<BusinessReceivingRequest>().AsNoTracking().SingleAsync(r => r.ScopeId == id);
            receivingId = receiving.Id; Assert.Null(receiving.ClockId); Assert.Null(receiving.AcknowledgedAt);
        }
        var receivingPath = $"/api/v1/projects/{scope.Project}/receiving-requests/{receivingId}";
        var supervisor = await sql.CreateUserAsync($"activation-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        var receivingSupervisor = await sql.CreateUserAsync($"activation-receiving-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        Guid reviewClockId; string reviewClockVersion; DateTimeOffset reviewOriginalDue;
        await using (var scopeDb = sql.CreateDbContext())
        {
            scopeDb.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = scope.Project,
                UserId = supervisor.Id,
                RoleCode = UserRoleCode.Supervisor,
                Status = ProjectMemberStatus.Active,
                ValidFrom = new(2000, 1, 1)
            });
            scopeDb.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = scope.Project,
                UserId = receivingSupervisor.Id,
                RoleCode = UserRoleCode.Supervisor,
                Status = ProjectMemberStatus.Active,
                ValidFrom = new(2000, 1, 1)
            });
            await scopeDb.SaveChangesAsync();
            var reviewClock = await scopeDb.Set<DeadlineClock>().AsNoTracking().SingleAsync(c => c.TargetId == id && c.Kind == DeadlineClockKind.ProjectManagerReview);
            reviewClockId = reviewClock.Id; reviewClockVersion = Convert.ToBase64String(reviewClock.RowVersion); reviewOriginalDue = reviewClock.OriginalDueAt;
            Assert.True(await new RoadGuardSystem.Repositories.Messaging.H6NotificationDispatchRepository(
                scopeDb, new WeeklyTestClock(reviewOriginalDue.AddMinutes(1))).ObserveClocksAsync(default) > 0);
        }
        Guid breachRequestId;
        await using (var sourceDb = sql.CreateDbContext())
        {
            var breach = await sourceDb.Set<BusinessReceivingRequest>().AsNoTracking()
                .SingleAsync(row => row.SourceKind == "ReviewBreach" && row.ScopeId == reviewClockId);
            breachRequestId = breach.Id;
            Assert.Equal(DeadlineClockKind.SupervisorEscalation, breach.Kind);
        }
        var clockPath = $"/api/v1/projects/{scope.Project}/clocks/{reviewClockId}";
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, clockPath + "/extensions",
            new { newDueAt = reviewOriginalDue.AddHours(4), reason = "PM cannot extend own review" }, version: reviewClockVersion)).StatusCode);
        await Login(client, supervisor.UserName!);
        var breachPath = $"/api/v1/projects/{scope.Project}/receiving-requests/{breachRequestId}";
        await using var futureFactory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services =>
            {
                foreach (var worker in services.Where(item => item.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                             item.ImplementationType == typeof(RoadGuardSystem.API.Workers.H6NotificationWorker)).ToArray())
                    services.Remove(worker);
                services.Replace(ServiceDescriptor.Singleton<TimeProvider>(
                    new WeeklyTestClock(reviewOriginalDue.AddMinutes(2))));
            });
        using var futureClient = futureFactory.CreateClient();
        futureClient.DefaultRequestHeaders.Authorization = client.DefaultRequestHeaders.Authorization;
        var breachRead = await futureClient.GetAsync(breachPath); Assert.Equal(HttpStatusCode.OK, breachRead.StatusCode);
        var breachVersion = (await breachRead.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString();
        var appointed = await Post(futureClient, breachPath + "/appointment",
            new { assigneeId = receivingSupervisor.Id, reason = "TEST_ONLY current escalation supervisor" }, version: breachVersion);
        Assert.Equal(HttpStatusCode.Created, appointed.StatusCode);
        var appointedView = await appointed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(receivingSupervisor.Id, appointedView.GetProperty("responsibleActorId").GetGuid());
        await using (var verifyDb = sql.CreateDbContext())
            Assert.Equal(receivingSupervisor.Id, (await verifyDb.Set<BusinessReceivingRequest>().AsNoTracking()
                .SingleAsync(row => row.Id == breachRequestId)).ResponsibleActorId);
        output.WriteLine(JsonSerializer.Serialize(new
        {
            proof = "SWG-017",
            environment = "TEST_HOST_E2E",
            status = 201,
            actorId = supervisor.Id,
            role = "Supervisor",
            projectId = scope.Project,
            taskId = id,
            reviewClockId,
            receivingRequestId = breachRequestId,
            assigneeId = receivingSupervisor.Id,
            producer = "H6NotificationDispatchRepository.ObserveClocksAsync",
            sourceKind = "ReviewBreach",
            request = new { assigneeId = receivingSupervisor.Id, reason = "TEST_ONLY current escalation supervisor" },
            persistedResponsibleActor = receivingSupervisor.Id
        }));
        var extensionKey = Guid.NewGuid().ToString();
        var extended = await Post(client, clockPath + "/extensions", new { newDueAt = reviewOriginalDue.AddHours(4), reason = "Current Supervisor review extension" }, extensionKey, reviewClockVersion);
        Assert.Equal(HttpStatusCode.Created, extended.StatusCode);
        var extendedJson = await extended.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(reviewOriginalDue, extendedJson.GetProperty("originalDueAt").GetDateTimeOffset());
        Assert.Equal(reviewOriginalDue.AddHours(4), extendedJson.GetProperty("currentDueAt").GetDateTimeOffset());
        Assert.Equal("PENDING_OWNER_DECISION", extendedJson.GetProperty("numericalLimitPolicy").GetString());
        using var extensionReplay = await Post(client, clockPath + "/extensions",
            new { newDueAt = reviewOriginalDue.AddHours(4), reason = "Current Supervisor review extension" }, extensionKey, reviewClockVersion);
        if (extensionReplay.StatusCode != HttpStatusCode.OK)
        {
            try { output.WriteLine(await sql.ReadDeadlockDiagnosticsAsync()); }
            catch (Exception diagnosticsError) { output.WriteLine($"Deadlock diagnostics unavailable: {diagnosticsError.GetType().Name}"); }
        }
        Assert.True(extensionReplay.StatusCode == HttpStatusCode.OK,
            $"Clock extension replay: {(int)extensionReplay.StatusCode}; body={await extensionReplay.Content.ReadAsStringAsync()}; server logs={logs.CombinedEntries}");
        var appointmentVersion = extendedJson.GetProperty("version").GetString();
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, clockPath + "/appointments",
            new { assigneeId = crew.Id, reason = "Wrong duty role" }, version: appointmentVersion)).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Post(client, clockPath + "/appointments",
            new { assigneeId = pm.Id, reason = "Current project PM review duty" }, version: appointmentVersion)).StatusCode);
        await Login(client, crew.UserName!);
        var waiting = await client.GetAsync(receivingPath); Assert.Equal(HttpStatusCode.OK, waiting.StatusCode);
        var waitingJson = await waiting.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Chưa xác nhận nhận", waitingJson.GetProperty("receivingState").GetString());
        Assert.Equal(JsonValueKind.Null, waitingJson.GetProperty("originalDueAt").ValueKind);
        var receivingVersion = waitingJson.GetProperty("version").GetString(); var receivingKey = Guid.NewGuid().ToString();
        var deviceTime = DateTimeOffset.UtcNow.AddDays(-1);
        var received = await Post(client, receivingPath + "/ack", new { claimedDeviceAt = deviceTime }, receivingKey, receivingVersion);
        Assert.Equal(HttpStatusCode.Created, received.StatusCode);
        var receivedJson = await received.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("Đã nhận yêu cầu", receivedJson.GetProperty("receivingState").GetString());
        Assert.Equal(receivedJson.GetProperty("acknowledgedAt").GetDateTimeOffset().AddHours(48), receivedJson.GetProperty("originalDueAt").GetDateTimeOffset());
        Assert.Equal(deviceTime, receivedJson.GetProperty("claimedDeviceAt").GetDateTimeOffset());
        var receivedAgain = await Post(client, receivingPath + "/ack", new { claimedDeviceAt = deviceTime }, receivingKey, receivingVersion);
        Assert.Equal(HttpStatusCode.OK, receivedAgain.StatusCode);
        Assert.Equal(receivedJson.GetRawText(), (await receivedAgain.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        await Login(client, other.UserName!);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(receivingPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, receivingPath + "/ack", new { claimedDeviceAt = deviceTime }, version: receivingVersion)).StatusCode);
        await Login(client, crew.UserName!); var uploadBody = new { projectId = scope.Project, targetId = id, purpose = "MEASUREMENT", fileName = "capture.jpg", mediaType = "image/jpeg", sizeBytes = 4, checksumSha256 = PhotoStorage.Hash };
        var upload = await Post(client, "/api/v1/uploads", uploadBody); Assert.Equal(HttpStatusCode.Created, upload.StatusCode); var uploadJson = await upload.Content.ReadFromJsonAsync<JsonElement>(); var uploadId = uploadJson.GetProperty("id").GetGuid(); var file = uploadJson.GetProperty("fileId").GetGuid();
        Assert.Equal(HttpStatusCode.OK, (await Post(client, $"/api/v1/uploads/{uploadId}/part-urls", new { partNumbers = new[] { 1 } })).StatusCode);
        var uploadState = await client.GetAsync($"/api/v1/uploads/{uploadId}"); Assert.Equal(HttpStatusCode.OK, uploadState.StatusCode);
        var complete = await Post(client, $"/api/v1/uploads/{uploadId}/complete", new { checksumSha256 = PhotoStorage.Hash, parts = new[] { new { partNumber = 1, eTag = "part" } } }, version: uploadState.Headers.ETag!.Tag.Trim('"')); Assert.True(complete.StatusCode == HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
        using (var verification = factory.Services.CreateScope()) { await verification.ServiceProvider.GetRequiredService<RoadGuardSystem.Services.Files.IUploadService>().ProcessOneVerificationAsync(); }
        var follow = new { originId = Guid.NewGuid(), startOriginId = start, parentSubmissionId = first.GetProperty("id").GetGuid(), measurements = new[] { new { sampleId = "area", type = "Area", value = 0m, state = "KNOWN", dimension = "AREA", unit = "m²", locationReason = "position checklist", instrument = "gauge", method = "area" } }, evidence = new[] { new { captureOriginId = Guid.NewGuid(), fileId = file, purpose = "MEASUREMENT", checksumSha256 = PhotoStorage.Hash, mediaType = "image/jpeg", capturedAt = DateTimeOffset.UtcNow } }, locationProof = new { kind = "POSITION_CHECKLIST", checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", observedRouteVersionId = scope.Route, observedChainageMeters = 5 }, captureType = "MEASUREMENT" };
        var submitted = await Post(client, path + "/submissions", follow, version: await Version(client, path)); Assert.Equal(HttpStatusCode.Created, submitted.StatusCode); var second = await submitted.Content.ReadFromJsonAsync<JsonElement>(); Assert.True(second.GetProperty("readiness").GetString() == "READY", second.GetRawText()); Assert.Equal(first.GetProperty("originalReviewDueAt").GetDateTimeOffset(), second.GetProperty("originalReviewDueAt").GetDateTimeOffset());
        var metadata = await client.GetAsync(path + $"/evidence/{file}"); Assert.Equal(HttpStatusCode.OK, metadata.StatusCode); var text = await metadata.Content.ReadAsStringAsync(); Assert.DoesNotContain("objectKey", text, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain("storageUri", text, StringComparison.OrdinalIgnoreCase); Assert.DoesNotContain(reporter.Id.ToString(), text, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(new byte[] { 255, 216, 255, 0 }, await client.GetByteArrayAsync(path + $"/evidence/{file}/content"));
        var imagePath = path + $"/evidence/{file}/content?imagePreview=640";
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.GetAsync(imagePath + "&sourceVersion=stale")).StatusCode);
        // This fixture contains only a JPEG prefix. Never fall back to unvalidated original bytes.
        using var badImage = await client.GetAsync(imagePath);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, badImage.StatusCode);
        Assert.Contains("preview_unavailable", await badImage.Content.ReadAsStringAsync());
        storage.FailOpen = true; var unavailable = await client.GetAsync(path + $"/evidence/{file}/content"); Assert.Equal(HttpStatusCode.ServiceUnavailable, unavailable.StatusCode); var unavailableBody = await unavailable.Content.ReadAsStringAsync(); Assert.Contains("storage_unavailable", unavailableBody); Assert.DoesNotContain("objectKey", unavailableBody, StringComparison.OrdinalIgnoreCase); storage.FailOpen = false;
        // Cached metadata and opaque file IDs must not become reusable authority.
        Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path + "/history")).StatusCode);
        await Login(client, reporter.UserName!);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + $"/evidence/{file}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + $"/evidence/{file}/content")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(imagePath)).StatusCode);
        await Login(client, crew.UserName!);
        storage.AfterOpen = async () => { await using var revoke = sql.CreateDbContext(); await revoke.Database.ExecuteSqlInterpolatedAsync($"UPDATE ProjectMembers SET Status=2 WHERE ProjectId={scope.Project} AND UserId={crew.Id}"); }; storage.Disposed = false;
        var racePath = genericDownload ? $"/api/v1/files/{file}/content" : path + $"/evidence/{file}/content";
        Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(racePath)).StatusCode); Assert.True(storage.Disposed); storage.AfterOpen = null;
        async Task<string> PrivateReadState()
        {
            await using var db = sql.CreateDbContext();
            return JsonSerializer.Serialize(new
            {
                files = await db.Files.AsNoTracking().Where(x => x.Id == file).Select(x => new { x.Id, x.SizeBytes, x.Checksum, x.StorageUri }).ToArrayAsync(),
                uploads = await db.UploadSessions.AsNoTracking().Where(x => x.FileId == file).Select(x => new { x.Id, x.Status, x.RowVersion }).ToArrayAsync(),
                tasks = await db.FieldInspectionTasks.AsNoTracking().Where(x => x.Id == id).Select(x => new { x.Id, x.Status, x.RowVersion }).ToArrayAsync()
            });
        }
        var stateAfterRevocation = await PrivateReadState();
        var opensAfterRevocation = storage.OpenCount;
        var urlsAfterRevocation = storage.PresignCount;
        foreach (var protectedPath in new[] { path, path + "/history", path + $"/evidence/{file}",
            path + $"/evidence/{file}/content", $"/api/v1/files/{file}", $"/api/v1/files/{file}/content" })
        {
            var deniedRead = await client.GetAsync(protectedPath);
            Assert.Equal(HttpStatusCode.Forbidden, deniedRead.StatusCode);
            var denial = await deniedRead.Content.ReadAsStringAsync();
            Assert.DoesNotContain("objectKey", denial, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("storageUri", denial, StringComparison.OrdinalIgnoreCase);
        }
        Assert.Equal(stateAfterRevocation, await PrivateReadState());
        Assert.Equal(opensAfterRevocation, storage.OpenCount);
        Assert.Equal(urlsAfterRevocation, storage.PresignCount);
        await Login(client, other.UserName!); Assert.Equal(HttpStatusCode.Forbidden, (await client.GetAsync(path + $"/evidence/{file}/content")).StatusCode);
        await Login(client, pm.UserName!); Assert.Equal(HttpStatusCode.Created, (await Post(client, path + "/reviews", new { submissionId = second.GetProperty("id").GetGuid(), decision = "CONFIRM", reason = "actual result" }, version: await Version(client, path))).StatusCode);
        Assert.Equal("Completed", (await client.GetFromJsonAsync<JsonElement>(path)).GetProperty("status").GetString());
        using (var currentCrew = factory.CreateClient())
        {
            await Login(currentCrew, crew.UserName!);
            var mobile = await currentCrew.GetFromJsonAsync<JsonElement>("/api/v1/me/inspection-tasks");
            // This fixture revoked Crew membership above. Completion must not restore list authority.
            Assert.DoesNotContain(mobile.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == id);
        }
        await using (var revoke = sql.CreateDbContext()) { await revoke.Database.ExecuteSqlInterpolatedAsync($"UPDATE ProjectMembers SET Status=2 WHERE ProjectId={scope.Project} AND UserId={pm.Id}"); }
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(weeklyPath)).StatusCode);
        await using (var retentionDb = sql.CreateDbContext())
        {
            var inventory = await new RoadGuardSystem.Repositories.Implementations.Retention.Huy02InspectionRetentionContributor(retentionDb)
                .ReadAsync(file, default);
            Assert.Contains(inventory.References, reference => reference.Kind == "WEEKLY_REVIEW_DIGEST" && reference.Id == weeklyDigestId);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(client, root, body, key)).StatusCode);
    }
    private static async Task Login(HttpClient client, string user) { var r = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = AuthenticationSqlServerFixture.EmailFor(user), password = "Current1!" }); Assert.Equal(HttpStatusCode.OK, r.StatusCode); client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()); }
    private static async Task<string> Version(HttpClient client, string path) { var r = await client.GetAsync(path); Assert.Equal(HttpStatusCode.OK, r.StatusCode); return (await r.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString()!; }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? key = null, string? version = null) { var r = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) }; r.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString()); if (version is not null) r.Headers.Add("If-Match", "\"" + version + "\""); return client.SendAsync(r); }
    internal static async Task<(Guid Project, Guid Route, Guid Set, Guid Defect, string Version)> Seed(AuthenticationSqlServerFixture sql, Guid pm, Guid crew, Guid other, Guid reporter, int srid = 32648, int? segmentSrid = null, EvidenceCaptureMetadata? capture = null)
    {
        await using var db = sql.CreateDbContext(); var now = DateTimeOffset.UtcNow; var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString(), "FIELD HTTP", null, srid, null, null, now); var road = RoadSection.Create(Guid.NewGuid(), project.Id, "fixture"); var line = new GeometryFactory(new PrecisionModel(), srid).CreateLineString(segmentSrid is null ? [new(0, 0), new(20, 0)] : [new(600000, 1200000), new(600020, 1200000)]); var route = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true, line, now, "fixture"); var set = RoadSegmentSet.Create(Guid.NewGuid(), route.Id); var segment = RoadSegment.Create(Guid.NewGuid(), set.Id, route.Id, 1); segment.SetGeometry(0, 20, 0, segmentSrid is null ? line : new GeometryFactory(new PrecisionModel(), segmentSrid.Value).CreateLineString(line.Coordinates)); var type = DefectType.Create("F" + Guid.NewGuid().ToString("N"), "FIELD");
        db.AddRange(project, road, route, set, segment, type, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm, new(2000, 1, 1)), new ProjectMember { Id = Guid.NewGuid(), ProjectId = project.Id, UserId = crew, RoleCode = UserRoleCode.RepairCrew, Status = ProjectMemberStatus.Active, ValidFrom = new(2000, 1, 1) }, new ProjectMember { Id = Guid.NewGuid(), ProjectId = project.Id, UserId = other, RoleCode = UserRoleCode.RepairCrew, Status = ProjectMemberStatus.Active, ValidFrom = new(2000, 1, 1) }); await db.SaveChangesAsync();
        var file = StoredFile.Create(Guid.NewGuid(), "reporter/private-" + Guid.NewGuid().ToString("N"), "source.jpg", "image/jpeg", 4, new string('b', 64), reporter, now, null); db.AddRange(file, FileScope.CreatePrivate(Guid.NewGuid(), file.Id, reporter, now)); await db.SaveChangesAsync(); var report = Report.Create(Guid.NewGuid(), reporter, "genuine noSurvey source", now, [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, "fixture-version", reporter, capture)]); var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now); incident.Triage(project.Id, CaseVerificationMethod.ExistingEvidence, "retained source", now); db.AddRange(report, incident); db.Set<HuyCaseReportLink>().Add(new() { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now }); await db.SaveChangesAsync();
        var facts = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id, "fixture-source"), project.Id, "fixture-geometry"); var accepted = await new CandidateDecisionRepository(db).SaveAcceptedAsync(pm, facts, CandidateDecisionKind.KeepNew, CandidateClassification.Create(route.Id, type.Code, null, DefectSeverity.Low, null), null, null, null, "PM keep-new", null, default);
        var version = await db.Defects.Where(x => x.Id == accepted.DefectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync(); return (project.Id, route.Id, set.Id, accepted.DefectId!.Value, Convert.ToBase64String(version));
    }
    private sealed class PhotoStorage : IUploadObjectStorage
    {
        public static string Hash => Convert.ToHexString(SHA256.HashData(new byte[] { 255, 216, 255, 0 })).ToLowerInvariant();
        public Task<string> InitiateAsync(string key, string type, CancellationToken cancellationToken = default) => Task.FromResult("multipart");
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string id, IReadOnlyList<int> parts, DateTimeOffset expires, CancellationToken cancellationToken = default) { PresignCount++; return Task.FromResult<IReadOnlyList<PresignedUploadPart>>(parts.Select(x => new PresignedUploadPart(x, "https://storage.invalid/part", expires)).ToArray()); }
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string id, IReadOnlyList<CompletedStoragePart> parts, CancellationToken cancellationToken = default) => Task.FromResult(new UploadObjectVerification(4, Hash, "image/jpeg"));
        public Func<Task>? AfterOpen; public bool Disposed; public bool FailOpen; public int OpenCount; public int PresignCount;
        public async Task<Stream> OpenReadAsync(string key, CancellationToken cancellationToken = default) { OpenCount++; if (FailOpen) throw new FileStorageException(FileStorageErrorCodes.StorageUnavailable, "Storage unavailable."); var stream = new TrackingStream(this); if (AfterOpen is not null) await AfterOpen(); return stream; }
        private sealed class TrackingStream(PhotoStorage owner) : MemoryStream(new byte[] { 255, 216, 255, 0 })
        { protected override void Dispose(bool disposing) { owner.Disposed = true; base.Dispose(disposing); } }
    }
}
