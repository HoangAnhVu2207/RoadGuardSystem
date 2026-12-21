using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class H3FieldInspectionWorkflowHttpTests
{
    [Theory]
    [InlineData("accept", "ACCEPTED")]
    [InlineData("reject", "REJECTED")]
    public async Task CrewActionValidatesTrimmedReasonBeforePersistingEffects(string action, string eventKind)
    {
        var pm = await sql.CreateUserAsync($"reason-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"reason-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"reason-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"reason-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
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
        });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var taskId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var path = $"{root}/{taskId}";
        await Login(client, crew.UserName!);
        var version = await Version(client, path);
        await using var db = sql.CreateDbContext();
        var original = await Snapshot();

        foreach (var reason in new[] { " \t ", $" {new string('r', 1001)} " })
        {
            using var invalid = await Post(client, $"{path}/{action}", new { reason }, version: version);
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            Assert.Equal("validation_error", (await invalid.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal(version, await Version(client, path));
            Assert.Equal(original, await Snapshot());
        }

        var boundary = new string('r', 1000);
        using var valid = await Post(client, $"{path}/{action}", new { reason = $" {boundary} " }, version: version);
        Assert.Equal(HttpStatusCode.Created, valid.StatusCode);
        var history = await db.FieldInspectionTaskEvents.AsNoTracking().SingleAsync(x => x.TaskId == taskId && x.Kind == eventKind);
        Assert.Equal(boundary, history.Reason);
        Assert.True(await db.OutboxMessages.AnyAsync(x => x.Id == history.Id));

        async Task<object> Snapshot() => new
        {
            TaskStatus = await db.FieldInspectionTasks.Where(x => x.Id == taskId).Select(x => x.Status).SingleAsync(),
            Assignment = await db.FieldInspectionAssignments.Where(x => x.FieldInspectionTaskId == taskId)
                .Select(x => new { x.Id, x.Status, x.EndedAt, x.Reason }).SingleAsync(),
            HistoryCount = await db.FieldInspectionTaskEvents.CountAsync(x => x.TaskId == taskId),
            OutboxCount = await db.OutboxMessages.CountAsync(x => x.PayloadJson.Contains(taskId.ToString()))
        };
    }
}
