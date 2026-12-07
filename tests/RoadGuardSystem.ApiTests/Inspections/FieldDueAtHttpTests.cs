using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class FieldDueAtHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Theory]
    [InlineData("NORMAL")]
    [InlineData("FAST_TRACK")]
    public async Task ProducersPreserveTheirExistingDueAtRulesAndUtcInstants(string mode)
    {
        await using var db = sql.CreateDbContext(); var source = await GenuineProtectedSource.Seed(db, sql);
        var instant = DateTimeOffset.UtcNow; var testClock = new FixedClock(instant);
        Guid? reassignTarget = null;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<TimeProvider>(); services.AddSingleton<TimeProvider>(testClock);
            services.PostConfigure<RoadGuardSystem.Services.Exports.ExportOptions>(x => x.UnicodeFontPath = Environment.GetEnvironmentVariable("RG_TEST_UNICODE_FONT") ?? x.UnicodeFontPath);
        });
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(x => x.Id == source.Pm)).Email!);
        using var supervisor = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(x => x.Id == source.Supervisor)).Email!);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var fieldRoot = $"/api/v1/projects/{source.Project}/field-inspection-tasks";
        var packageRoot = $"/api/v1/projects/{source.Project}/repair-packages";
        var package = await Body(await Post(pm, packageRoot, new
        {
            defectId = source.Defect,
            defectVersion,
            obligations = Enumerable.Range(0, 7).Select(i => new
            {
                kind = "FORMAL_REPAIR",
                mandatory = true,
                scope = new { physicalRoadId = source.Road, routeVersionId = source.Route, segmentSetId = source.Set, fromMeters = i, toMeters = i + 0.5m, offsetFromMeters = 0, offsetToMeters = 1 },
                reason = "TEST_ONLY due-date scope"
            }).ToArray(),
            reason = "TEST_ONLY DueAt HTTP boundary"
        }, '"' + defectVersion + '"'), 201);
        var packageId = package.GetProperty("id").GetGuid();
        var obligations = await db.RepairObligations.Where(x => x.DefectId == source.Defect).OrderBy(x => x.Scope.From).Select(x => x.Id).ToArrayAsync();
        Guid? policyId = null;
        if (mode == "FAST_TRACK")
        {
            var type = await db.Defects.Where(x => x.Id == source.Defect).Select(x => x.DefectTypeCode).SingleAsync();
            var policies = $"/api/v1/projects/{source.Project}/repair-policies";
            using var draftResponse = await Post(pm, policies + "/drafts", new { defectTypeCode = type, checklistVersion = "due-v1", measurements = Array.Empty<object>(), stopConditions = Array.Empty<string>(), reason = "TEST_ONLY" });
            var draft = await Body(draftResponse, 201);
            policyId = (await Body(await Post(pm, policies + $"/drafts/{draft.GetProperty("id").GetGuid()}/publish", new { reason = "TEST_ONLY" }, draftResponse.Headers.ETag!.Tag), 201)).GetProperty("id").GetGuid();
        }
        var dates = new JsonNode?[] { null, JsonValue.Create(DateTimeOffset.MinValue), JsonValue.Create(instant.AddDays(-1)), JsonValue.Create(instant), JsonValue.Create(instant.AddDays(1)), JsonValue.Create(instant.AddDays(1).ToOffset(TimeSpan.FromHours(7))), JsonValue.Create("not-a-date") };
        for (var i = 0; i < dates.Length; i++)
        {
            var task = JsonSerializer.SerializeToNode(new
            {
                defectId = source.Defect,
                defectVersion,
                sourceKind = "REPORTER",
                routeVersionId = source.Route,
                segmentSetId = source.Set,
                purpose = "PRE_MEASUREMENT",
                requiredMeasurementType = 4,
                measurementScope = "{}",
                assignedToUserId = source.Crew
            })!.AsObject();
            if (dates[i] is not null) task["dueAt"] = dates[i]!.DeepClone();
            using var measured = await Post(pm, fieldRoot, task);
            if (i is 0 or 1 or 2 or 3 or 6)
            {
                var problem = await Body(measured, i is 2 or 3 ? 422 : 400);
                Assert.Equal(i is 2 or 3 ? "due_at_must_be_future" : "validation_error", problem.GetProperty("code").GetString());
                if (i is 2 or 3) Assert.Equal("dueAt", problem.GetProperty("field").GetString());
            }
            else
            {
                var created = await Body(measured, 201); var id = created.GetProperty("id").GetGuid();
                var expected = i == 2 ? instant.AddDays(-1) : i == 3 ? instant : instant.AddDays(1);
                var detail = await Body(await pm.GetAsync(fieldRoot + "/" + id));
                Assert.Equal(expected.UtcTicks, detail.GetProperty("dueAt").GetDateTimeOffset().UtcTicks);
                Assert.Equal(TimeSpan.Zero, detail.GetProperty("dueAt").GetDateTimeOffset().Offset);
                Assert.Equal(expected, await db.FieldInspectionTasks.Where(x => x.Id == id).Select(x => x.DueAt).SingleAsync());
                if (i == 4) reassignTarget = id;
            }
            var packageVersion = (await Body(await pm.GetAsync(packageRoot))).GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == packageId).GetProperty("version").GetString();
            var proposed = await Body(await Post(pm, packageRoot + $"/{packageId}/items", new { obligationId = obligations[i], mode, repairPlan = "TEST_ONLY DueAt plan", checklistVersion = "due-v1", reason = "TEST_ONLY" }, '"' + packageVersion + '"'), 201);
            var itemPath = packageRoot + $"/{packageId}/items/{proposed.GetProperty("id").GetGuid()}";
            if (mode == "NORMAL") await Body(await Post(supervisor, itemPath + "/approve", new { reason = "TEST_ONLY" }, await Version(supervisor, itemPath)), 201);
            task["purpose"] = "POST_REPAIR";
            using var assigned = await Post(pm, itemPath + "/assign", new { task, policyRevisionId = policyId, reason = "TEST_ONLY" }, await Version(pm, itemPath));
            if (i is 0 or 1 or 2 or 3 or 6)
            {
                var problem = await Body(assigned, i is 2 or 3 ? 422 : 400);
                Assert.Equal(i is 2 or 3 ? "due_at_must_be_future" : "validation_error", problem.GetProperty("code").GetString());
                if (i is 2 or 3) Assert.Equal("task.dueAt", problem.GetProperty("field").GetString());
                continue;
            }
            await Body(assigned, 201);
            var repairTask = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.RepairItemId == proposed.GetProperty("id").GetGuid());
            var expectedRepair = instant.AddDays(1);
            Assert.Equal(expectedRepair, repairTask.DueAt);
            Assert.Equal(TimeSpan.Zero, repairTask.DueAt.Offset);
            var reopened = await Body(await pm.GetAsync(fieldRoot + "/" + repairTask.Id));
            Assert.Equal(expectedRepair, reopened.GetProperty("dueAt").GetDateTimeOffset());
        }
        var replacement = await sql.CreateUserAsync("due-crew-" + Guid.NewGuid().ToString("N"), "Current1!", RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.RepairCrew);
        db.ProjectMembers.Add(new RoadGuardSystem.BusinessObjects.Projects.ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = source.Project,
            UserId = replacement.Id,
            RoleCode = RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.RepairCrew,
            ValidFrom = new(2000, 1, 1),
            Status = RoadGuardSystem.aBusinessObjects.Commons.ProjectMemberStatus.Active
        });
        await db.SaveChangesAsync();
        testClock.Now = instant.AddMinutes(1);
        var targetPath = fieldRoot + "/" + reassignTarget!.Value;
        await Body(await Post(pm, targetPath + "/reassign", new { assignedToUserId = replacement.Id, reason = "TEST_ONLY reassign keeps DueAt" }, await Version(pm, targetPath)), 201);
        Assert.Equal(instant.AddDays(1), (await Body(await pm.GetAsync(targetPath))).GetProperty("dueAt").GetDateTimeOffset());
    }
    private sealed class FixedClock(DateTimeOffset now) : TimeProvider { public DateTimeOffset Now { get; set; } = now; public override DateTimeOffset GetUtcNow() => Now; }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object input, string? version = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString()); if (version is not null) request.Headers.Add("If-Match", version);
        return client.SendAsync(request);
    }
    private static async Task<string> Version(HttpClient client, string path) { using var response = await client.GetAsync(path); await Body(response); return response.Headers.ETag!.Tag; }
    private static async Task<JsonElement> Body(HttpResponseMessage response, int expected = 200)
    {
        var body = await response.Content.ReadAsStringAsync(); Assert.True((int)response.StatusCode == expected, $"Expected {expected}, got {(int)response.StatusCode}: {body}");
        return JsonDocument.Parse(body).RootElement.Clone();
    }
}
