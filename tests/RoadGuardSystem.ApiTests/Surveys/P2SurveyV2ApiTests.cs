using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using FluentAssertions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.BusinessObjects.Warranties;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;

namespace RoadGuardSystem.ApiTests.Surveys;

[Trait("TaskId", "P2-054/P2-055/P2-011/P2-012")]
[Collection(AuthenticationApiFixture.Name)]
public sealed class P2SurveyV2ApiTests
{
    private readonly AuthenticationSqlServerFixture _sql;

    public P2SurveyV2ApiTests(AuthenticationSqlServerFixture sql) => _sql = sql;

    [Theory]
    [InlineData("WEEKLY", 53, "2027-08-30")]
    [InlineData("MONTHLY", 13, "2027-08-31")]
    public async Task RecurringPlanIsBoundedByWarrantyAndOnlyAssignsOneOccurrenceAtATime(
        string frequency, int expectedCount, string expectedLastDate)
    {
        var supervisor = await _sql.CreateUserAsync($"survey-series-s-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        var manager = await _sql.CreateUserAsync($"survey-series-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var droneOperator = await _sql.CreateUserAsync($"survey-series-op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var replacement = await _sql.CreateUserAsync($"survey-series-next-op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        await using var factory = new AuthenticationWebApplicationFactory(_sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await AuthenticateAsync(client, supervisor.UserName!);
        var projectId = await CreateProjectAsync(client, manager.Id);
        var routeVersionId = await CreateRoadSectionAsync(client, projectId);
        await AuthenticateAsync(client, manager.UserName!);
        var segmentSetId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        Guid warrantyId;
        await using (var db = _sql.CreateDbContext())
        {
            var road = await db.RoadSectionVersions.Where(row => row.Id == routeVersionId).Select(row => row.RoadSectionId).SingleAsync();
            db.ProjectMembers.AddRange(new[] { droneOperator.Id, replacement.Id }.Select(userId => new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                UserId = userId,
                RoleCode = UserRoleCode.DroneOperator,
                ValidFrom = new DateOnly(2026, 1, 1),
                Status = ProjectMemberStatus.Active
            }));
            db.RoadSegmentSets.Add(RoadSegmentSet.Create(segmentSetId, routeVersionId));
            var route = await db.RoadSectionVersions.SingleAsync(row => row.Id == routeVersionId);
            db.RoadSegments.Add(CreateMeasuredSegment(segmentId, segmentSetId, route));
            warrantyId = await db.Warranties.Where(row => row.ProjectId == projectId).Select(row => row.Id).SingleAsync();
            db.Warranties.Add(Warranty.Create(Guid.NewGuid(), projectId, road, null, new(2026, 8, 31),
                new(2026, 9, 1), new(2027, 7, 31), null, WarrantyScope.RoadSection, null, null, WarrantyStatus.Active));
            await db.SaveChangesAsync();
        }

        var scope = new[] { new { routeVersionId, segmentSetId, segmentIds = new[] { segmentId }, targetBand = "SURFACE" } };
        var planPath = $"/api/v1/projects/{projectId}/survey-plans";
        var recurrence = new { frequency, untilWarrantyEnd = true };
        var planInput = new { scope, plannedAt = "2026-08-31T08:00:00+07:00", surveyType = "PERIODIC", warrantyId, recurrence };
        using var ambiguous = await Post(planPath, new { scope, planInput.plannedAt, planInput.surveyType, recurrence });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, ambiguous.StatusCode);
        Assert.Equal("survey_warranty_selection_required", (await ambiguous.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var outside = await Post(planPath, planInput with { plannedAt = "2027-08-31T23:01:00+07:00" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, outside.StatusCode);
        Assert.Equal("application/problem+json", outside.Content.Headers.ContentType!.MediaType);
        var problem = await outside.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_outside_warranty", problem.GetProperty("code").GetString());
        Assert.Equal("plannedAt", problem.GetProperty("field").GetString());
        Assert.Equal(warrantyId, problem.GetProperty("warrantyId").GetGuid());
        Assert.Equal("2027-08-31", problem.GetProperty("warrantyEndDate").GetString());
        Assert.True(Guid.TryParse(problem.GetProperty("correlationId").GetString(), out _));

        var key = Guid.NewGuid().ToString();
        using var create = await Post(planPath, planInput, key);
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        var result = await create.Content.ReadFromJsonAsync<JsonElement>();
        var planId = result.GetProperty("id").GetGuid();
        var slots = result.GetProperty("occurrences").EnumerateArray().ToArray();
        await using (var versionDb = _sql.CreateDbContext())
        {
            var rows = await versionDb.SurveyPlanOccurrences.AsNoTracking().Where(x => x.SeriesPlanId == planId).ToDictionaryAsync(x => x.Id);
            using var freshWeb = await WebCookieTestClient.Login(factory, manager.Email!);
            freshWeb.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var freshGet = await freshWeb.GetAsync($"/api/v1/survey-plans/{planId}");
            Assert.Equal(HttpStatusCode.OK, freshGet.StatusCode);
            var actualSlots = (await freshGet.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("occurrences").EnumerateArray().ToArray();
            foreach (var slot in actualSlots)
                Assert.Equal(Convert.ToBase64String(rows[slot.GetProperty("id").GetGuid()].RowVersion), slot.GetProperty("version").GetString());
            Assert.Equal(rows.Count, actualSlots.Length);
            var afterRows = await versionDb.SurveyPlanOccurrences.AsNoTracking().Where(x => x.SeriesPlanId == planId).ToArrayAsync();
            foreach (var row in afterRows) Assert.Equal(rows[row.Id].RowVersion, row.RowVersion);
            if (Environment.GetEnvironmentVariable("RG_WEB_READ_EVIDENCE") is { } output)
                await File.WriteAllTextAsync(output + ".occurrences-" + frequency + ".json", await freshGet.Content.ReadAsStringAsync());
        }
        Assert.Equal(expectedCount, slots.Length);
        Assert.Equal(expectedCount, result.GetProperty("occurrenceCount").GetInt32());
        Assert.Equal(expectedLastDate, result.GetProperty("lastPlannedAt").GetDateTimeOffset().ToOffset(TimeSpan.FromHours(7)).ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        // Move one unmaterialized occurrence directly, without creating an artificial task/plan.
        using var webManager = await WebCookieTestClient.Login(factory, manager.Email!);
        var pending = slots[2]; var pendingId = pending.GetProperty("id").GetGuid();
        var pendingVersion = "\"" + pending.GetProperty("version").GetString() + "\"";
        var occurrencePath = $"/api/v1/survey-plans/{planId}/occurrences/{pendingId}/postpone";
        var moveKey = Guid.NewGuid().ToString();
        var moveBody = new { plannedAt = pending.GetProperty("plannedStartAt").GetDateTimeOffset().AddDays(1), reason = "Move one pending occurrence" };
        using var moveRequest = new HttpRequestMessage(HttpMethod.Post, occurrencePath) { Content = JsonContent.Create(moveBody) };
        moveRequest.Headers.Add("Idempotency-Key", moveKey); moveRequest.Headers.Add("If-Match", pendingVersion);
        using var webSupervisor = await WebCookieTestClient.Login(factory, supervisor.Email!);
        using (var denied = await Move(webSupervisor, moveBody, Guid.NewGuid().ToString(), pendingVersion)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        var outsidePm = await _sql.CreateUserAsync("occurrence-outside-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        using var webOutside = await WebCookieTestClient.Login(factory, outsidePm.Email!);
        using (var denied = await Move(webOutside, moveBody, Guid.NewGuid().ToString(), pendingVersion)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        webManager.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using (var denied = await Move(webManager, moveBody, Guid.NewGuid().ToString(), pendingVersion)) Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
        await WebCookieTestClient.RefreshCsrf(webManager);
        using var movedResponse = await webManager.SendAsync(moveRequest);
        Assert.True(movedResponse.StatusCode == HttpStatusCode.OK, await movedResponse.Content.ReadAsStringAsync());
        var moved = await movedResponse.Content.ReadFromJsonAsync<JsonElement>();
        if (Environment.GetEnvironmentVariable("RG_CLOSEOUT_EVIDENCE") is { } evidenceDirectory)
        {
            Directory.CreateDirectory(evidenceDirectory);
            await File.WriteAllTextAsync(Path.Combine(evidenceDirectory, "schedule-" + frequency + ".json"), JsonSerializer.Serialize(new { environment = "ISOLATED_SQL_HTTP", projectId, planId, initial = result, moved }));
        }
        Assert.Equal(pendingId, moved.GetProperty("id").GetGuid());
        Assert.Null(moved.GetProperty("surveyPlanId").GetString());
        Assert.Equal(moveBody.plannedAt, moved.GetProperty("plannedStartAt").GetDateTimeOffset());
        Assert.NotEqual(pending.GetProperty("version").GetString(), moved.GetProperty("version").GetString());
        using var moveReplay = await Post(occurrencePath, moveBody, moveKey, pendingVersion);
        Assert.Equal(moved.GetRawText(), (await moveReplay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        using var staleOccurrence = await Post(occurrencePath, moveBody, version: pendingVersion);
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleOccurrence.StatusCode);
        using (var outsideWarranty = await Move(webManager, new { plannedAt = "2027-09-02T08:00:00+07:00", reason = "TEST_ONLY outside warranty" }, Guid.NewGuid().ToString(), movedResponse.Headers.ETag!.Tag))
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, outsideWarranty.StatusCode);
            Assert.Equal("survey_outside_warranty", (await outsideWarranty.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        using (var collision = await Move(webManager, new { plannedAt = slots[1].GetProperty("plannedStartAt").GetDateTimeOffset(), reason = "TEST_ONLY duplicate slot" }, Guid.NewGuid().ToString(), movedResponse.Headers.ETag!.Tag))
            Assert.Equal(HttpStatusCode.Conflict, collision.StatusCode);
        using (var materialized = await Post($"/api/v1/survey-plans/{planId}/occurrences/{slots[0].GetProperty("id").GetGuid()}/postpone", moveBody, version: '"' + slots[0].GetProperty("version").GetString() + '"'))
        {
            Assert.Equal(HttpStatusCode.Conflict, materialized.StatusCode);
            Assert.Equal("survey_occurrence_materialized", (await materialized.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        using var afterMove = await client.GetAsync($"/api/v1/survey-plans/{planId}");
        var currentSlots = (await afterMove.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("occurrences").EnumerateArray().ToArray();
        Assert.Equal(expectedCount, currentSlots.Length);
        var movedSlot = currentSlots.Single(x => x.GetProperty("id").GetGuid() == pendingId);
        Assert.Equal(moved.GetProperty("version").GetString(), movedSlot.GetProperty("version").GetString());
        await using (var slotDb = _sql.CreateDbContext())
            Assert.Equal(Convert.ToBase64String((await slotDb.SurveyPlanOccurrences.AsNoTracking().SingleAsync(x => x.Id == pendingId)).RowVersion), movedSlot.GetProperty("version").GetString());

        foreach (var original in slots.Where(x => x.GetProperty("id").GetGuid() != pendingId))
        {
            var current = currentSlots.Single(x => x.GetProperty("id").GetGuid() == original.GetProperty("id").GetGuid());
            Assert.Equal(original.GetRawText(), current.GetRawText());
        }
        await using (var movedDb = _sql.CreateDbContext())
        {
            Assert.Single(await movedDb.SurveyPlans.Where(x => x.ProjectId == projectId).ToArrayAsync());
            Assert.Empty(await movedDb.SurveyRequests.Where(x => x.ProjectId == projectId).ToArrayAsync());
            Assert.Equal(1, await movedDb.AuditLogs.CountAsync(x => x.EntityId == pendingId && x.EventType == "survey_occurrence_postponed"));
        }
        var raceBody = new { plannedAt = moveBody.plannedAt.AddDays(1), reason = "TEST_ONLY concurrent one-slot change" };
        var raced = await Task.WhenAll(Move(webManager, raceBody, Guid.NewGuid().ToString(), movedResponse.Headers.ETag!.Tag), Move(webManager, raceBody, Guid.NewGuid().ToString(), movedResponse.Headers.ETag!.Tag));
        Assert.Equal(new[] { 200, 412 }, raced.Select(x => (int)x.StatusCode).Order());
        foreach (var response in raced) response.Dispose();
        async Task<HttpResponseMessage> Move(HttpClient session, object input, string receiptKey, string rowVersion)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, occurrencePath) { Content = JsonContent.Create(input) };
            request.Headers.Add("Idempotency-Key", receiptKey); request.Headers.Add("If-Match", rowVersion);
            return await session.SendAsync(request);
        }
        var conflictDate = slots[1].GetProperty("plannedStartAt").GetDateTimeOffset();
        using var reschedule = await Post($"/api/v1/survey-plans/{planId}/postpone",
            new { reason = "New launch window", plannedAt = conflictDate }, version: create.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Conflict, reschedule.StatusCode);
        Assert.Equal("survey_schedule_conflict", (await reschedule.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        using var replay = await Post(planPath, planInput, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(result.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        using var changed = await Post(planPath, planInput with { plannedAt = "2026-09-01T08:00:00+07:00" }, key);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);

        var taskPath = $"/api/v1/projects/{projectId}/survey-tasks";
        var taskInput = new { scope, planInput.surveyType, planId, operatorId = droneOperator.Id, occurrenceId = slots[1].GetProperty("id").GetGuid() };
        using var busy = await Post(taskPath, taskInput);
        Assert.Equal(HttpStatusCode.Conflict, busy.StatusCode);
        Assert.Equal("survey_schedule_conflict", (await busy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await using (var db = _sql.CreateDbContext())
        {
            var first = await db.SurveyPlans.SingleAsync(row => row.Id == planId);
            first.MarkTaskCreated();
            first.Complete();
            await db.SaveChangesAsync();
        }
        var taskKey = Guid.NewGuid().ToString();
        using var invalidDue = await Post(taskPath, new
        {
            scope,
            planInput.surveyType,
            planId,
            taskInput.operatorId,
            taskInput.occurrenceId,
            dueAt = "2027-09-01T00:00:00+07:00"
        }, taskKey);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, invalidDue.StatusCode);
        Assert.Equal("dueAt", (await invalidDue.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("field").GetString());
        using var assign = await Post(taskPath, taskInput, taskKey);
        Assert.Equal(HttpStatusCode.Created, assign.StatusCode);
        using var assignReplay = await Post(taskPath, taskInput, taskKey);
        Assert.Equal(HttpStatusCode.Created, assignReplay.StatusCode);
        Assert.Equal(await assign.Content.ReadAsStringAsync(), await assignReplay.Content.ReadAsStringAsync());
        var task = await assign.Content.ReadFromJsonAsync<JsonElement>();
        var reassignPath = $"/api/v1/survey-tasks/{task.GetProperty("id").GetGuid()}/reassign";
        var change = new { operatorId = replacement.Id, reason = "Replace unavailable Operator", dueAt = "2027-09-01T00:00:00+07:00" };
        var changeKey = Guid.NewGuid().ToString();
        using var rejectReassignment = await Post(reassignPath, change, changeKey, assign.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, rejectReassignment.StatusCode);
        var rejectedChange = await rejectReassignment.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_outside_warranty", rejectedChange.GetProperty("code").GetString());
        Assert.Equal("dueAt", rejectedChange.GetProperty("field").GetString());
        using var reassign = await Post(reassignPath, change with { dueAt = "2027-08-31T23:59:00+07:00" }, changeKey, assign.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, reassign.StatusCode);
        var read = await client.GetFromJsonAsync<JsonElement>($"/api/v1/survey-plans/{planId}");
        Assert.Equal("IN_PROGRESS", read.GetProperty("occurrences")[1].GetProperty("status").GetString());
        await using var verify = _sql.CreateDbContext();
        Assert.Equal(2, await verify.SurveyPlans.CountAsync(row => row.ProjectId == projectId));
        Assert.Equal(expectedCount, await verify.SurveyPlanOccurrences.CountAsync(row => row.SeriesPlanId == planId));
        Assert.Single(await verify.SurveyRequests.Where(row => row.ProjectId == projectId).ToArrayAsync());
        // Deliberately incomplete isolated series: GET must not regenerate rows or rewrite the original receipt.
        await verify.SurveyPlanOccurrences.Where(row => row.SeriesPlanId == planId).ExecuteDeleteAsync();
        using var incompleteRead = await client.GetAsync($"/api/v1/survey-plans/{planId}");
        Assert.Equal(HttpStatusCode.OK, incompleteRead.StatusCode);
        Assert.False((await incompleteRead.Content.ReadFromJsonAsync<JsonElement>()).TryGetProperty("occurrences", out _));
        Assert.Equal(0, await verify.SurveyPlanOccurrences.CountAsync(row => row.SeriesPlanId == planId));
        using var unchangedReceipt = await Post(planPath, planInput, key);
        Assert.Equal(result.GetRawText(), (await unchangedReceipt.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        await verify.ProjectMembers.Where(x => x.ProjectId == projectId && x.UserId == manager.Id)
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        using var revokedReplay = await Post(occurrencePath, moveBody, moveKey, pendingVersion);
        Assert.Equal(HttpStatusCode.Forbidden, revokedReplay.StatusCode);


        async Task<HttpResponseMessage> Post(string path, object payload, string? idempotencyKey = null, string? version = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
            request.Headers.Add("Idempotency-Key", idempotencyKey ?? Guid.NewGuid().ToString());
            if (version is not null) request.Headers.Add("If-Match", version);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public async Task SurveyV2Endpoints_CreateReplayPostponeWithConcurrencyAndReadScope()
    {
        var supervisor = await _sql.CreateUserAsync($"p2_v2_supervisor_{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        var manager = await _sql.CreateUserAsync($"p2_v2_manager_{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var operatorUser = await _sql.CreateUserAsync($"p2_v2_operator_{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var otherOperator = await _sql.CreateUserAsync($"p2_v2_other_operator_{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var clock = new MutableClock(DateTimeOffset.UtcNow);
        await using var factory = new AuthenticationWebApplicationFactory(_sql.ConnectionString,
            configureTestServices: services => { services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(clock); });
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await AuthenticateAsync(client, supervisor.UserName!);
        var projectId = await CreateProjectAsync(client, manager.Id);
        var routeVersionId = await CreateRoadSectionAsync(client, projectId);
        await AuthenticateAsync(client, manager.UserName!);

        var segmentSetId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        var adjacentSegmentId = Guid.NewGuid();
        await using (var context = _sql.CreateDbContext())
        {
            await context.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO ProjectMembers (Id,ProjectId,UserId,RoleCode,IsPrimary,ValidFrom,Status) VALUES ({Guid.NewGuid()},{projectId},{operatorUser.Id},{"DRONE_OPERATOR"},{false},{new DateOnly(2026, 1, 1)},{(byte)ProjectMemberStatus.Active})");
            context.RoadSegmentSets.Add(RoadSegmentSet.Create(segmentSetId, routeVersionId));
            var route = await context.RoadSectionVersions.SingleAsync(row => row.Id == routeVersionId);
            var measuredLine = new NetTopologySuite.LinearReferencing.LengthIndexedLine(route.Geometry);
            var middle = route.Geometry.Length / 2;
            AddPart(segmentId, 1, 0, middle);
            AddPart(adjacentSegmentId, 2, middle, route.Geometry.Length);
            await context.SaveChangesAsync();

            void AddPart(Guid id, int sequence, double from, double to)
            {
                var part = RoadSegment.Create(id, segmentSetId, routeVersionId, sequence);
                part.SetGeometry(from, to, 0, (NetTopologySuite.Geometries.LineString)measuredLine.ExtractLine(from, to));
                context.RoadSegments.Add(part);
            }
        }
        var scope = new[] { new { routeVersionId, segmentSetId, segmentIds = new[] { segmentId }, targetBand = "SURFACE" } };
        using (var invalidRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{projectId}/survey-plans")
        {
            Content = JsonContent.Create(new
            {
                scope = new[] { new { routeVersionId, segmentSetId = Guid.NewGuid(), segmentIds = new[] { Guid.NewGuid() }, targetBand = "SURFACE" } },
                plannedAt = "2026-10-01T08:00:00Z",
                surveyType = "BASELINE"
            })
        })
        {
            invalidRequest.Headers.Add("Idempotency-Key", "p2-plan-invalid-scope-001");
            var invalid = await client.SendAsync(invalidRequest);
            invalid.StatusCode.Should().Be(HttpStatusCode.Conflict);
        }
        await using (var verification = _sql.CreateDbContext())
        {
            (await verification.SurveyPlans.AsNoTracking().CountAsync(plan => plan.ProjectId == projectId))
                .Should().Be(0);
        }
        var planRequest = new { scope, plannedAt = "2026-10-01T08:00:00Z", surveyType = "BASELINE" };
        using var createPlanRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{projectId}/survey-plans") { Content = JsonContent.Create(planRequest) };
        createPlanRequest.Headers.Add("Idempotency-Key", "p2-plan-api-001");
        var createdPlan = await client.SendAsync(createPlanRequest);
        createdPlan.StatusCode.Should().Be(HttpStatusCode.Created);
        var planBody = await createdPlan.Content.ReadFromJsonAsync<JsonElement>();
        var planId = planBody.GetProperty("id").GetGuid();
        var planVersion = planBody.GetProperty("version").GetString()!;
        createdPlan.Headers.ETag!.Tag.Should().Be($"\"{planVersion}\"");

        using var duplicatePlanRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{projectId}/survey-plans") { Content = JsonContent.Create(planRequest) };
        duplicatePlanRequest.Headers.Add("Idempotency-Key", "p2-plan-api-duplicate");
        var duplicatePlan = await client.SendAsync(duplicatePlanRequest);
        duplicatePlan.StatusCode.Should().Be(HttpStatusCode.Conflict);

        using var replayRequest = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{projectId}/survey-plans") { Content = JsonContent.Create(planRequest) };
        replayRequest.Headers.Add("Idempotency-Key", "p2-plan-api-001");
        var replay = await client.SendAsync(replayRequest);
        replay.StatusCode.Should().Be(HttpStatusCode.Created);

        var postponed = await PostponeAsync(client, planId, "p2-postpone-api-001", planVersion);
        postponed.StatusCode.Should().Be(HttpStatusCode.OK);
        var postponedVersion = (await postponed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString()!;
        postponedVersion.Should().NotBe(planVersion);

        var stale = await PostponeAsync(client, planId, "p2-postpone-api-stale", planVersion);
        stale.StatusCode.Should().Be(HttpStatusCode.PreconditionFailed);

        var taskInput = new
        {
            scope,
            surveyType = "BASELINE",
            operatorId = operatorUser.Id,
            dueAt = "2026-10-04T17:00:00Z",
            accessPoint = (object?)null
        };
        var directTaskPath = $"/api/v1/projects/{projectId}/survey-tasks";
        using var overlappingTask = new HttpRequestMessage(HttpMethod.Post, directTaskPath) { Content = JsonContent.Create(taskInput) };
        overlappingTask.Headers.Add("Idempotency-Key", "p2-task-api-overlapping");
        using var blockedTask = await client.SendAsync(overlappingTask);
        Assert.Equal(HttpStatusCode.Conflict, blockedTask.StatusCode);
        var overlap = await blockedTask.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_scope_overlap", overlap.GetProperty("code").GetString());
        Assert.Equal(planId, overlap.GetProperty("existingPlanId").GetGuid());

        using var taskRequest = new HttpRequestMessage(HttpMethod.Post, directTaskPath)
        {
            Content = JsonContent.Create(taskInput with { scope = new[] { scope[0] with { segmentIds = new[] { adjacentSegmentId } } } })
        };
        taskRequest.Headers.Add("Idempotency-Key", "p2-task-api-001");
        using var task = await client.SendAsync(taskRequest);
        task.StatusCode.Should().Be(HttpStatusCode.Created);
        var taskBody = await task.Content.ReadFromJsonAsync<JsonElement>();
        taskBody.GetProperty("status").GetString().Should().Be("NEW_ASSIGNED");
        taskBody.GetProperty("dueAt").GetDateTimeOffset().Should().Be(new DateTimeOffset(2026, 10, 4, 17, 0, 0, TimeSpan.Zero));
        var taskId = taskBody.GetProperty("id").GetGuid();
        var planRow = await CollectionAssertions.Contains(client, $"/api/v1/projects/{projectId}/survey-plans", planId, "id", "projectId", "plannedAt", "status", "version", "plannedEndAt", "scopeSummary", "scopeAvailability", "surveyType");
        Assert.Equal(postponedVersion, planRow.GetProperty("version").GetString());
        var taskRow = await CollectionAssertions.Contains(client, $"/api/v1/projects/{projectId}/survey-tasks", taskId, "id", "projectId", "operatorId", "status", "version", "supplementTaskId", "planId", "operatorDisplayName", "operatorNameSource", "dueAt", "datasetCount", "scopeSummary", "scopeAvailability", "surveyType", "parentTaskId");
        Assert.Equal("BASELINE", planRow.GetProperty("surveyType").GetString());
        Assert.Equal("BASELINE", taskRow.GetProperty("surveyType").GetString());
        Assert.Equal(JsonValueKind.Null, taskRow.GetProperty("parentTaskId").ValueKind);
        Assert.Equal(operatorUser.Id, taskRow.GetProperty("operatorId").GetGuid());

        var planPath = $"/api/v1/survey-plans/{planId}";
        var taskPath = $"/api/v1/survey-tasks/{taskId}";
        using var webPm = await WebCookieTestClient.Login(factory, manager.Email!);
        using var webSup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        webPm.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        webSup.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var webPlan = await webPm.GetAsync(planPath);
        using var webTask = await webPm.GetAsync(taskPath);
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.OK }, new[] { webPlan.StatusCode, webTask.StatusCode });
        Assert.Equal(planId, (await webPlan.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(taskId, (await webTask.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(postponedVersion, webPlan.Headers.ETag!.Tag.Trim('"'));
        Assert.Equal(task.Headers.ETag, webTask.Headers.ETag);

        var outsider = await _sql.CreateUserAsync($"p2_v2_outside_{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var reporter = await _sql.CreateUserAsync($"p2_v2_reporter_{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        using var webOutside = await WebCookieTestClient.Login(factory, outsider.Email!);
        using var webReporter = await WebCookieTestClient.Login(factory, reporter.Email!);
        using var webOperator = await WebCookieTestClient.Login(factory, operatorUser.Email!);
        using var webOtherOperator = await WebCookieTestClient.Login(factory, otherOperator.Email!);
        foreach (var path in new[] { planPath, taskPath })
        {
            Assert.Equal(HttpStatusCode.OK, (await webSup.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.OK, (await client.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await webOutside.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await webReporter.GetAsync(path)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await webOperator.GetAsync(taskPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webOperator.GetAsync(planPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webOtherOperator.GetAsync(taskPath)).StatusCode);
        using var webWorkPackage = await webPm.GetAsync(taskPath + "/work-package");
        Assert.Equal(HttpStatusCode.OK, webWorkPackage.StatusCode);
        Assert.Equal(taskId, (await webWorkPackage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("task").GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await webOutside.GetAsync(taskPath + "/work-package")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webReporter.GetAsync(taskPath + "/work-package")).StatusCode);
        using var anonymous = factory.CreateClient();
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(taskPath + "/work-package")).StatusCode);
        var datasetsPath = taskPath + "/datasets";
        webPm.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var emptyDatasets = await webPm.GetAsync(datasetsPath);
        Assert.Equal(HttpStatusCode.OK, emptyDatasets.StatusCode);
        var emptyPage = await emptyDatasets.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Empty(emptyPage.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, emptyPage.GetProperty("nextCursor").ValueKind);
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(datasetsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webOutside.GetAsync(datasetsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webOperator.GetAsync(datasetsPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await webReporter.GetAsync(datasetsPath)).StatusCode);
        using var missingTask = await webPm.GetAsync($"/api/v1/survey-tasks/{Guid.NewGuid()}/datasets");
        Assert.Equal(HttpStatusCode.NotFound, missingTask.StatusCode);
        Assert.Equal("survey_request_not_found", (await missingTask.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        foreach (var query in new[] { "limit=0", "limit=101", "limit=abc", "cursor=", "cursor=!", "limit=2&limit=3" })
        {
            using var badPage = await webPm.GetAsync(datasetsPath + "?" + query);
            Assert.Equal(HttpStatusCode.BadRequest, badPage.StatusCode);
            Assert.Equal("validation_error", (await badPage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        clock.Now += TimeSpan.FromHours(13);
        Assert.Equal(HttpStatusCode.Unauthorized, (await webPm.GetAsync(planPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await webPm.GetAsync(taskPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await webPm.GetAsync(taskPath + "/work-package")).StatusCode);
        clock.Now -= TimeSpan.FromHours(13);

        var read = await client.GetAsync($"/api/v1/survey-tasks/{taskId}");
        read.StatusCode.Should().Be(HttpStatusCode.OK);
        (await read.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("operatorId").GetGuid().Should().Be(operatorUser.Id);

        await AuthenticateAsync(client, otherOperator.UserName!);
        var denied = await client.GetAsync($"/api/v1/survey-tasks/{taskId}");
        denied.StatusCode.Should().Be(HttpStatusCode.Forbidden);
        await using (var verification = _sql.CreateDbContext())
        {
            (await verification.SurveyPlans.AsNoTracking().CountAsync(plan => plan.ProjectId == projectId))
                .Should().Be(1, "duplicate and replay requests must not create another plan");
            (await verification.SurveyPlanPostponements.AsNoTracking().CountAsync(item => item.SurveyPlanId == planId))
                .Should().Be(1, "stale concurrency requests must not add a postponement");
            (await verification.SurveyRequests.AsNoTracking().CountAsync(item => item.Id == taskId && item.ProjectId == projectId))
                .Should().Be(1);
        }
    }

    [Fact]
    public async Task WebPmCreatesPlanAndAssignsOperatorThenReadsBothWithCookie()
    {
        var supervisor = await _sql.CreateUserAsync($"survey-web-s-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        var pm = await _sql.CreateUserAsync($"survey-web-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var outsider = await _sql.CreateUserAsync($"survey-web-outside-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var droneOperator = await _sql.CreateUserAsync($"survey-web-op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        await using var factory = new AuthenticationWebApplicationFactory(_sql.ConnectionString);
        using var setup = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await AuthenticateAsync(setup, supervisor.UserName!);
        var projectId = await CreateProjectAsync(setup, pm.Id);
        var routeVersionId = await CreateRoadSectionAsync(setup, projectId);
        var segmentSetId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        await using (var db = _sql.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                UserId = droneOperator.Id,
                RoleCode = UserRoleCode.DroneOperator,
                ValidFrom = new DateOnly(2026, 1, 1),
                Status = ProjectMemberStatus.Active
            });
            db.RoadSegmentSets.Add(RoadSegmentSet.Create(segmentSetId, routeVersionId));
            var route = await db.RoadSectionVersions.SingleAsync(row => row.Id == routeVersionId);
            db.RoadSegments.Add(CreateMeasuredSegment(segmentId, segmentSetId, route));
            await db.SaveChangesAsync();
        }

        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        using var wrongProject = await WebCookieTestClient.Login(factory, outsider.Email!);
        using var wrongRole = await WebCookieTestClient.Login(factory, droneOperator.Email!);
        var scope = new[] { new { routeVersionId, segmentSetId, segmentIds = new[] { segmentId }, targetBand = "SURFACE" } };
        var planPath = $"/api/v1/projects/{projectId}/survey-plans";
        var taskPath = $"/api/v1/projects/{projectId}/survey-tasks";
        var planInput = new { scope, plannedAt = "2026-10-01T08:00:00Z", surveyType = "BASELINE" };
        var plan = await CreateWithChecks(planPath, planInput);
        var planId = plan.GetProperty("id").GetGuid();
        var taskInput = new { scope, surveyType = "BASELINE", operatorId = droneOperator.Id, planId, dueAt = "2026-10-04T17:00:00Z", accessPoint = (object?)null };
        using var missingOperator = await Create(web, taskPath, taskInput with { operatorId = Guid.NewGuid() }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.NotFound, missingOperator.StatusCode);
        Assert.Equal("identity_user_not_found", (await missingOperator.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var task = await CreateWithChecks(taskPath, taskInput);
        var taskId = task.GetProperty("id").GetGuid();

        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var planRow = await CollectionAssertions.Contains(web, planPath, planId, "id", "projectId", "plannedAt", "status", "version", "plannedEndAt", "scopeSummary", "scopeAvailability", "surveyType");
        Assert.NotEqual(plan.GetProperty("version").GetString(), planRow.GetProperty("version").GetString());
        Assert.Equal("IN_PROGRESS", planRow.GetProperty("status").GetString());
        var taskRow = await CollectionAssertions.Contains(web, taskPath, taskId, "id", "projectId", "operatorId", "status", "version", "supplementTaskId", "planId", "operatorDisplayName", "operatorNameSource", "dueAt", "datasetCount", "scopeSummary", "scopeAvailability", "surveyType", "parentTaskId");
        Assert.Equal("BASELINE", planRow.GetProperty("surveyType").GetString());
        Assert.Equal("BASELINE", taskRow.GetProperty("surveyType").GetString());
        Assert.Equal(JsonValueKind.Null, taskRow.GetProperty("parentTaskId").ValueKind);
        Assert.Equal(droneOperator.Id, taskRow.GetProperty("operatorId").GetGuid());
        var planRead = await web.GetFromJsonAsync<JsonElement>($"/api/v1/survey-plans/{planId}");
        Assert.Equal(planId, planRead.GetProperty("id").GetGuid());
        Assert.Equal(planRow.GetProperty("version").GetString(), planRead.GetProperty("version").GetString());
        Assert.Equal("IN_PROGRESS", planRead.GetProperty("status").GetString());
        var taskRead = await web.GetFromJsonAsync<JsonElement>($"/api/v1/survey-tasks/{taskId}");
        Assert.Equal(taskId, taskRead.GetProperty("id").GetGuid());
        Assert.Equal(droneOperator.Id, taskRead.GetProperty("operatorId").GetGuid());
        await using var verify = _sql.CreateDbContext();
        Assert.Equal(planId, (await verify.SurveyRequests.SingleAsync(item => item.ProjectId == projectId)).SurveyPlanId);
        Assert.Equal(planId, (await verify.SurveyPlans.SingleAsync(item => item.ProjectId == projectId)).Id);

        async Task<JsonElement> CreateWithChecks(string path, object body)
        {
            var key = Guid.NewGuid().ToString();
            using var outside = await Create(wrongProject, path, body, key);
            Assert.Equal(HttpStatusCode.Forbidden, outside.StatusCode);
            using var denied = await Create(wrongRole, path, body, key);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

            web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var missing = await Create(web, path, body, key);
            Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode);
            Assert.Equal("csrf_failed", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            web.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid");
            using var invalid = await Create(web, path, body, key);
            Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);
            Assert.Equal("csrf_failed", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

            await WebCookieTestClient.RefreshCsrf(web);
            using var created = await Create(web, path, body, key);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var result = await created.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(result.GetProperty("version").GetString(), created.Headers.ETag!.Tag.Trim('"'));
            using var replay = await Create(web, path, body, key);
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.Equal(created.Headers.ETag, replay.Headers.ETag);
            Assert.Equal(created.Headers.Location, replay.Headers.Location);
            Assert.Equal(result.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
            return result;
        }

        static async Task<HttpResponseMessage> Create(HttpClient client, string path, object body, string key)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", key);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public async Task RecurringPlansAllowAdjacentThreeKilometerScopesAndRejectOversizedScope()
    {
        var supervisor = await _sql.CreateUserAsync($"survey-scope-s-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        var manager = await _sql.CreateUserAsync($"survey-scope-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var droneOperator = await _sql.CreateUserAsync($"survey-scope-op-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        await using var factory = new AuthenticationWebApplicationFactory(_sql.ConnectionString);
        using var setup = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        await AuthenticateAsync(setup, supervisor.UserName!);
        var projectId = await CreateProjectAsync(setup, manager.Id);
        var routeVersionId = await CreateRoadSectionAsync(setup, projectId, 6002);
        var segmentSetId = Guid.NewGuid();
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var raceLeft = Guid.NewGuid();
        var raceRight = Guid.NewGuid();
        var geometry = new NetTopologySuite.Geometries.GeometryFactory(new NetTopologySuite.Geometries.PrecisionModel(), 32648);
        await using (var db = _sql.CreateDbContext())
        {
            db.ProjectMembers.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                UserId = droneOperator.Id,
                RoleCode = UserRoleCode.DroneOperator,
                ValidFrom = new DateOnly(2026, 1, 1),
                Status = ProjectMemberStatus.Active
            });
            db.RoadSegmentSets.Add(RoadSegmentSet.Create(segmentSetId, routeVersionId));
            AddSegment(first, 1, 0, 3000);
            AddSegment(second, 2, 3000, 6000);
            AddSegment(raceLeft, 3, 6000, 6001);
            AddSegment(raceRight, 4, 6001, 6002);
            await db.SaveChangesAsync();

            void AddSegment(Guid id, int sequence, double from, double to)
            {
                var row = RoadSegment.Create(id, segmentSetId, routeVersionId, sequence);
                row.SetGeometry(from, to, 0, geometry.CreateLineString([new(500000d + from, 1100000d), new(500000d + to, 1100000d)]));
                db.RoadSegments.Add(row);
            }
        }

        using var web = await WebCookieTestClient.Login(factory, manager.Email!);
        var planPath = $"/api/v1/projects/{projectId}/survey-plans";
        var taskPath = $"/api/v1/projects/{projectId}/survey-tasks";
        using var tooLong = await CreatePlan(second, raceLeft);
        await AssertLengthExceeded(tooLong);
        using var tooLongDirect = await Post(taskPath, new
        {
            scope = Scope([second, raceLeft]),
            operatorId = droneOperator.Id,
            surveyType = "BASELINE"
        });
        await AssertLengthExceeded(tooLongDirect);
        foreach (var surveyType in new[] { "BASELINE", "AD_HOC" })
        {
            using var oversizedPlan = await Post(planPath, new
            {
                scope = Scope([second, raceLeft]),
                plannedAt = "2026-12-20T08:00:00+07:00",
                surveyType
            });
            await AssertLengthExceeded(oversizedPlan);
        }
        var sharedKey = Guid.NewGuid().ToString();
        var sameKey = await Task.WhenAll(CreatePlanWithKey(sharedKey, first), CreatePlanWithKey(sharedKey, first));
        JsonElement planA;
        try
        {
            planA = await ReadCreated(sameKey[0]);
            Assert.Equal(planA.GetRawText(), (await ReadCreated(sameKey[1])).GetRawText());
            Assert.Equal(sameKey[0].Headers.ETag, sameKey[1].Headers.ETag);
        }
        finally
        {
            foreach (var response in sameKey)
                response.Dispose();
        }
        using var secondPlan = await CreatePlan(second);
        var planB = await ReadCreated(secondPlan);
        Assert.NotEqual(planA.GetProperty("id").GetGuid(), planB.GetProperty("id").GetGuid());
        using var missingOccurrence = await Post(taskPath, new
        {
            scope = Scope([first]),
            planId = planA.GetProperty("id").GetGuid(),
            operatorId = droneOperator.Id,
            surveyType = "PERIODIC"
        });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missingOccurrence.StatusCode);
        var missingOccurrenceProblem = await missingOccurrence.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_recurrence_invalid", missingOccurrenceProblem.GetProperty("code").GetString());
        Assert.Equal("occurrenceId", missingOccurrenceProblem.GetProperty("field").GetString());

        var taskA = await Assign(planA, first, 0);
        var taskB = await Assign(planB, second, 0);
        Assert.NotEqual(taskA.GetProperty("id").GetGuid(), taskB.GetProperty("id").GetGuid());
        Assert.Equal(droneOperator.Id, taskA.GetProperty("operatorId").GetGuid());
        Assert.Equal(droneOperator.Id, taskB.GetProperty("operatorId").GetGuid());
        using var duplicateOccurrence = await PostAssignment(planA, first, 0);
        Assert.Equal(HttpStatusCode.Conflict, duplicateOccurrence.StatusCode);
        var duplicateOccurrenceProblem = await duplicateOccurrence.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_plan_state_conflict", duplicateOccurrenceProblem.GetProperty("code").GetString());

        var taskAId = taskA.GetProperty("id").GetGuid();
        var taskBId = taskB.GetProperty("id").GetGuid();
        // Model a closed first B occurrence while the corresponding A occurrence still needs a supplement.
        await using (var db = _sql.CreateDbContext())
        {
            var needsSupplement = await db.SurveyRequests.SingleAsync(row => row.Id == taskAId);
            needsSupplement.MarkSupplementRequired();
            var completed = await db.SurveyRequests.SingleAsync(row => row.Id == taskBId);
            completed.Accept();
            completed.MarkSubmitted();
            completed.Complete();
            var completedPlan = await db.SurveyPlans.SingleAsync(row => row.Id == completed.SurveyPlanId);
            completedPlan.Complete();
            await db.SaveChangesAsync();
        }
        var nextB = await Assign(planB, second, 1);
        Assert.Equal(droneOperator.Id, nextB.GetProperty("operatorId").GetGuid());
        Assert.NotEqual(taskB.GetProperty("id").GetGuid(), nextB.GetProperty("id").GetGuid());
        var stillPending = await web.GetFromJsonAsync<JsonElement>($"/api/v1/survey-tasks/{taskAId}");
        Assert.Equal("SUPPLEMENT_REQUIRED", stillPending.GetProperty("status").GetString());

        var competing = await Task.WhenAll(CreatePlan(raceLeft), CreatePlan(raceLeft, raceRight));
        try
        {
            Assert.Equal(new[] { 201, 409 }, competing.Select(response => (int)response.StatusCode).Order());
            var created = await ReadCreated(competing.Single(response => response.StatusCode == HttpStatusCode.Created));
            var conflict = competing.Single(response => response.StatusCode == HttpStatusCode.Conflict);
            var problem = await conflict.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("survey_scope_overlap", problem.GetProperty("code").GetString());
            Assert.Equal(created.GetProperty("id").GetGuid(), problem.GetProperty("existingPlanId").GetGuid());
            await using var verify = _sql.CreateDbContext();
            Assert.Equal(4, await verify.SurveyPlans.CountAsync(row => row.ProjectId == projectId));
            Assert.Equal(3, await verify.SurveyRequests.CountAsync(row => row.ProjectId == projectId));
        }
        finally
        {
            foreach (var response in competing)
                response.Dispose();
        }

        var adHocRace = await Task.WhenAll(
            Post(planPath, new
            {
                scope = Scope([raceLeft]),
                plannedAt = "2026-12-20T08:00:00+07:00",
                surveyType = "AD_HOC"
            }),
            Post(taskPath, new
            {
                scope = Scope([raceLeft]),
                operatorId = droneOperator.Id,
                surveyType = "AD_HOC"
            }));
        try
        {
            Assert.Equal(new[] { 201, 409 }, adHocRace.Select(response => (int)response.StatusCode).Order());
            var planWon = adHocRace[0].StatusCode == HttpStatusCode.Created;
            var winner = await ReadCreated(adHocRace[planWon ? 0 : 1]);
            var problem = await adHocRace[planWon ? 1 : 0].Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("survey_scope_overlap", problem.GetProperty("code").GetString());
            Assert.Equal(winner.GetProperty("id").GetGuid(),
                problem.GetProperty(planWon ? "existingPlanId" : "existingTaskId").GetGuid());
        }
        finally
        {
            foreach (var response in adHocRace)
                response.Dispose();
        }

        // Model a plan persisted before the distance limit. A short subset cannot bypass the
        // limit on new assignments to an oversized periodic plan.
        var oldPlanId = Guid.NewGuid();
        Guid oldOccurrenceId;
        await using (var db = _sql.CreateDbContext())
        {
            var roadSectionId = await db.RoadSectionVersions.Where(row => row.Id == routeVersionId)
                .Select(row => row.RoadSectionId).SingleAsync();
            var warrantyId = await db.Warranties.Where(row => row.ProjectId == projectId)
                .Select(row => row.Id).SingleAsync();
            var plannedStart = new DateTimeOffset(2027, 1, 3, 1, 0, 0, TimeSpan.Zero);
            var oldPlan = SurveyPlan.Create(oldPlanId, projectId, roadSectionId, plannedStart, plannedStart.AddHours(1),
                SurveyType.Periodic, SurveyPlanStatus.Planned, JsonSerializer.Serialize(Scope([second, raceLeft])), routeVersionId);
            oldPlan.SetBandScope();
            oldPlan.SetWarranty(warrantyId);
            db.SurveyPlans.Add(oldPlan);
            var oldOccurrence = SurveyPlanOccurrence.Create(oldPlanId, new SurveyScheduleSlot(plannedStart, plannedStart.AddHours(1)), oldPlanId);
            oldOccurrenceId = oldOccurrence.Id;
            db.SurveyPlanOccurrences.Add(oldOccurrence);
            db.SurveyPlanScopes.Add(SurveyPlanScope.Create(Guid.NewGuid(), oldPlanId, routeVersionId, segmentSetId,
                JsonSerializer.Serialize(new[] { second, raceLeft }), "SURFACE"));
            await db.SaveChangesAsync();
        }

        using var oldAssignment = await Post(taskPath, new
        {
            scope = Scope([second]),
            operatorId = droneOperator.Id,
            surveyType = "PERIODIC",
            planId = oldPlanId,
            occurrenceId = oldOccurrenceId
        });
        var assignmentProblem = await AssertLengthExceeded(oldAssignment);
        Assert.Equal(oldPlanId, assignmentProblem.GetProperty("planId").GetGuid());
        Assert.Equal(oldOccurrenceId, assignmentProblem.GetProperty("occurrenceId").GetGuid());

        var oldPlanPath = $"/api/v1/survey-plans/{oldPlanId}";
        using var oldPlanRead = await web.GetAsync(oldPlanPath);
        oldPlanRead.EnsureSuccessStatusCode();
        var oldPlanVersion = oldPlanRead.Headers.ETag!.Tag;
        using var cannotCloseUnassignedPlan = await Post(oldPlanPath + "/complete", new
        {
            sources = new[] { new { taskId = taskBId, datasetId = Guid.NewGuid(), assessmentId = Guid.NewGuid() } },
            reason = "Unassigned legacy plan remains open"
        }, oldPlanVersion);
        Assert.Equal(HttpStatusCode.Conflict, cannotCloseUnassignedPlan.StatusCode);
        var completionProblem = await cannotCloseUnassignedPlan.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("survey_plan_completion_blocked", completionProblem.GetProperty("code").GetString());
        Assert.Equal("plan_not_in_progress", completionProblem.GetProperty("reasonCode").GetString());
        using var persistedPlan = await web.GetAsync(oldPlanPath);
        persistedPlan.EnsureSuccessStatusCode();
        Assert.Equal(oldPlanVersion, persistedPlan.Headers.ETag!.Tag);
        Assert.Equal("PLANNED", (await persistedPlan.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("status").GetString());

        object Scope(Guid[] ids) => new[] { new { routeVersionId, segmentSetId, segmentIds = ids, targetBand = "SURFACE" } };

        Task<HttpResponseMessage> CreatePlan(params Guid[] ids) => CreatePlanWithKey(Guid.NewGuid().ToString(), ids);

        Task<HttpResponseMessage> CreatePlanWithKey(string key, params Guid[] ids) => Post(planPath, new
        {
            scope = Scope(ids),
            plannedAt = "2026-12-20T08:00:00+07:00",
            surveyType = "PERIODIC",
            recurrence = new { frequency = "WEEKLY", untilWarrantyEnd = true }
        }, key: key);

        async Task<JsonElement> Assign(JsonElement plan, Guid segmentId, int occurrenceIndex)
        {
            using var response = await PostAssignment(plan, segmentId, occurrenceIndex);
            return await ReadCreated(response);
        }

        Task<HttpResponseMessage> PostAssignment(JsonElement plan, Guid segmentId, int occurrenceIndex) => Post(taskPath, new
        {
            scope = Scope([segmentId]),
            planId = plan.GetProperty("id").GetGuid(),
            occurrenceId = plan.GetProperty("occurrences")[occurrenceIndex].GetProperty("id").GetGuid(),
            operatorId = droneOperator.Id,
            surveyType = "PERIODIC"
        });

        async Task<HttpResponseMessage> Post(string path, object input, string? version = null, string? key = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
            request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
            if (version is not null) request.Headers.Add("If-Match", version);
            return await web.SendAsync(request);
        }

        static async Task<JsonElement> AssertLengthExceeded(HttpResponseMessage response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.UnprocessableEntity, $"Expected 422, received {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal("survey_scope_length_exceeded", problem.GetProperty("code").GetString());
            Assert.Equal(3001m, problem.GetProperty("selectedLengthMeters").GetDecimal());
            Assert.Equal(3000, problem.GetProperty("maxLengthMeters").GetInt32());
            return problem;
        }

        static async Task<JsonElement> ReadCreated(HttpResponseMessage response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.Created, $"Expected 201, received {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static async Task<HttpResponseMessage> PostponeAsync(HttpClient client, Guid planId, string key, string version)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/survey-plans/{planId}/postpone") { Content = JsonContent.Create(new { reason = "Weather delay" }) };
        request.Headers.Add("Idempotency-Key", key);
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\"");
        return await client.SendAsync(request);
    }

    private async Task<Guid> CreateProjectAsync(HttpClient client, Guid managerId)
    {
        var response = await VerifiedProjectHandoverFixture.CreateProjectAsync(_sql, client, new
        {
            projectCode = $"P2V2-{Guid.NewGuid():N}",
            name = "P2 V2 API project",
            engineeringUtmSrid = 32648,
            startDate = "2026-09-01",
            endDate = "2027-08-31",
            primaryProjectManagerUserId = managerId,
            handover = new { documentNo = $"HD-{Guid.NewGuid():N}", handoverDate = "2026-08-31" },
            warrantyEndDate = "2027-08-31",
            operationId = Guid.NewGuid()
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("projectId").GetGuid();
    }

    private static RoadSegment CreateMeasuredSegment(Guid segmentId, Guid segmentSetId, RoadSectionVersion route)
    {
        var segment = RoadSegment.Create(segmentId, segmentSetId, route.Id, 1);
        segment.SetGeometry(0, route.Geometry.Length, 0, route.Geometry);
        return segment;
    }

    private static async Task<Guid> CreateRoadSectionAsync(HttpClient client, Guid projectId, double? lengthMeters = null)
    {
        var response = await client.PostAsJsonAsync($"/api/v1/projects/{projectId}/road-sections", new
        {
            code = $"RS-{Guid.NewGuid():N}",
            srid = 32648,
            coordinates = new[] { new { x = 500000d, y = 1100000d }, new { x = 500000d + (lengthMeters ?? 100d), y = lengthMeters.HasValue ? 1100000d : 1100100d } },
            effectiveFrom = "2026-09-21T08:00:00+07:00",
            changeReason = "Initial alignment",
            operationId = Guid.NewGuid()
        });
        response.StatusCode.Should().Be(HttpStatusCode.Created);
        return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("roadSectionVersionId").GetGuid();
    }

    private static async Task AuthenticateAsync(HttpClient client, string username)
    {
        var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = AuthenticationSqlServerFixture.EmailFor(username), password = "Current1!" });
        login.EnsureSuccessStatusCode();
        var body = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", body.GetProperty("accessToken").GetString());
    }

    private sealed class MutableClock(DateTimeOffset initial) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = initial;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
