using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Spatial;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class CrewTaskAssignmentHttpTests
{
    [Fact]
    public async Task PM11WorklistAndDraftApplyMeasurementEligibilityPerDefect()
    {
        await using var db = fixture.CreateDbContext();
        var scenario = await Seed(db);
        var sections = await db.RoadSectionVersions.Where(x => scenario.SectionIds.Contains(x.RoadSectionId)).ToArrayAsync();
        var first = sections.Single(s => s.RoadSectionId == scenario.SectionIds[0]);
        var second = sections.Single(s => s.RoadSectionId == scenario.SectionIds[1]);
        var outside = await db.RoadSections.Where(s => s.ProjectId == scenario.ProjectId && !scenario.SectionIds.Contains(s.Id))
            .Join(db.RoadSectionVersions, s => s.Id, v => v.RoadSectionId, (_, v) => v.Id).FirstAsync();
        var selected = Enumerable.Range(0, 5).Select(i => MeasurementDefect(scenario.ProjectId,
            i < 2 ? first.Id : second.Id)).ToArray();
        var open = MeasurementDefect(scenario.ProjectId, first.Id, DefectStatus.Open);
        var closed = MeasurementDefect(scenario.ProjectId, first.Id, DefectStatus.Closed);
        var patch = MeasurementDefect(scenario.ProjectId, first.Id, code: "REPAIR_PATCH");
        var otherRouteDefect = MeasurementDefect(scenario.ProjectId, outside, DefectStatus.Resolved);
        db.AddRange(selected);
        db.AddRange(open, closed, patch, otherRouteDefect);
        await db.SaveChangesAsync();

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, scenario.Manager.Email!);
        await PublishPolicy(pm, scenario.ProjectId);
        var worklist = $"/api/v1/projects/{scenario.ProjectId}/defects/worklist?routeId={scenario.RouteId}";

        async Task ReadEligibility(Guid id, bool allowed, string? reason)
        {
            var body = await pm.GetFromJsonAsync<JsonElement>(worklist);
            var row = Assert.Single(body.GetProperty("items").EnumerateArray(), r => r.GetProperty("defectId").GetGuid() == id);
            Assert.Equal(allowed, row.GetProperty("canAssignMeasurement").GetBoolean());
            Assert.Equal(reason, row.GetProperty("measurementBlockReason").GetString());
        }

        await ReadEligibility(selected[0].Id, true, null);
        await ReadEligibility(closed.Id, false, "defect_closed");
        var deadline = DateTimeOffset.UtcNow.AddHours(4);
        var draft = new CrewTaskDraftInput("MEASURE", scenario.RouteId, selected.Select(d => d.Id).ToArray(), [], deadline);
        await Draft(pm, scenario.Tasks, draft);

        async Task Reject(CrewTaskDraftInput input, string code, string reason, Guid? defectId, string field = "defectIds")
        {
            using var response = await Post(pm, scenario.Tasks, input);
            var problem = await AssertProblem(response, HttpStatusCode.UnprocessableEntity, code);
            AssertMeasurementIssue(Assert.Single(problem.GetProperty("issues").EnumerateArray()), "defects", field, reason, defectId);
        }

        await Reject(draft with { DefectIds = [open.Id] }, "invalid_scope", "not_verified", open.Id);
        await Reject(draft with { DefectIds = [closed.Id] }, "invalid_scope", "defect_closed", closed.Id);
        await Reject(draft with { DefectIds = [patch.Id] }, "invalid_scope", "type_not_measurable", patch.Id, "code");
        await Reject(draft with { DefectIds = [otherRouteDefect.Id] }, "invalid_scope", "out_of_scope", otherRouteDefect.Id);
        await Reject(draft with { DefectIds = [selected[0].Id, selected[0].Id] }, "validation_error", "duplicate", selected[0].Id);
        await Reject(draft with { DefectIds = [] }, "validation_error", "empty", null);

        var expired = DateTimeOffset.UtcNow.AddDays(-1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRouteSections SET WarrantyEndsAt={expired}
            WHERE ProjectId={scenario.ProjectId} AND RouteId={scenario.RouteId} AND RoadSectionVersionId={second.Id}
            """);
        await ReadEligibility(selected[2].Id, false, "section_expired");
        await Reject(draft with { DefectIds = [selected[2].Id] }, "invalid_scope", "section_expired", selected[2].Id);
    }

    [Fact]
    public async Task PM11OfferReturnsChangedDefectsAndPreservesDraftWithoutAssignment()
    {
        await using var db = fixture.CreateDbContext();
        var scenario = await Seed(db);
        var first = await db.RoadSectionVersions.SingleAsync(x => x.RoadSectionId == scenario.SectionIds[0]);
        var second = await db.RoadSectionVersions.SingleAsync(x => x.RoadSectionId == scenario.SectionIds[1]);
        var defects = Enumerable.Range(0, 5).Select(i => MeasurementDefect(scenario.ProjectId, i < 3 ? first.Id : second.Id)).ToArray();
        db.AddRange(defects);
        await db.SaveChangesAsync();

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, scenario.Manager.Email!);
        var revision = await PublishPolicy(pm, scenario.ProjectId);
        var draft = await Draft(pm, scenario.Tasks, new("MEASURE", scenario.RouteId, defects.Select(d => d.Id).ToArray(),
            [], DateTimeOffset.UtcNow.AddHours(4)));
        var path = scenario.Tasks + "/" + draft.Id;
        db.Entry(defects[1]).Property(d => d.Status).CurrentValue = DefectStatus.Resolved;
        db.Entry(defects[3]).Property(d => d.Geometry).CurrentValue = MeasurementGeometry(106.7012);
        await db.SaveChangesAsync();

        var input = new CrewTaskAssignInput(scenario.CrewA.Id, revision);
        var key = Guid.NewGuid();
        for (var attempt = 0; attempt < 2; attempt++)
        {
            using var response = await Post(pm, path + "/assign", input, draft.Tag, key);
            var problem = await AssertProblem(response, HttpStatusCode.Conflict, "task_scope_changed");
            Assert.False(string.IsNullOrWhiteSpace(problem.GetProperty("correlationId").GetString()));
            var issues = problem.GetProperty("issues").EnumerateArray().ToDictionary(i => i.GetProperty("defectId").GetGuid());
            Assert.Equal(2, issues.Count);
            AssertMeasurementIssue(issues[defects[1].Id], "defects", "defectIds", "defect_resolved", defects[1].Id);
            AssertMeasurementIssue(issues[defects[3].Id], "defects", "point", "point_changed", defects[3].Id);
        }

        using var read = await pm.GetAsync(path);
        var task = await Body(read, HttpStatusCode.OK);
        Assert.Equal(draft.Tag, Tag(read));
        Assert.Equal("DRAFT", task.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, task.GetProperty("assignmentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, task.GetProperty("revisionId").ValueKind);
        Assert.Single(task.GetProperty("history").EnumerateArray());
        Assert.Equal(0, await CountHolds(db, scenario.ProjectId));
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ProjectFastTrackPolicyPins WHERE TaskId={draft.Id} AND ProjectId={scenario.ProjectId}
            """).SingleAsync());
    }

    [Fact]
    public async Task PM11LegacyMeasurementDraftStaysReadableAndRequiresNewDraftBeforeOffer()
    {
        await using var db = fixture.CreateDbContext();
        var scenario = await Seed(db);
        var section = await db.RoadSectionVersions.SingleAsync(x => x.RoadSectionId == scenario.SectionIds[0]);
        var defect = MeasurementDefect(scenario.ProjectId, section.Id);
        db.Add(defect);
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, scenario.Manager.Email!);
        var revision = await PublishPolicy(pm, scenario.ProjectId);
        var draft = await Draft(pm, scenario.Tasks, new("MEASURE", scenario.RouteId, [defect.Id], [], DateTimeOffset.UtcNow.AddHours(4)));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET WorkScope=JSON_MODIFY(WorkScope, '$.measurementStamp', NULL)
            WHERE ProjectId={scenario.ProjectId} AND Id={draft.Id}
            """);
        var path = scenario.Tasks + "/" + draft.Id;
        var read = await pm.GetFromJsonAsync<JsonElement>(path);
        Assert.Equal(defect.Id, Assert.Single(read.GetProperty("defects").EnumerateArray()).GetProperty("defectId").GetGuid());
        var assign = new CrewTaskAssignInput(scenario.CrewA.Id, revision);
        using var offer = await Post(pm, path + "/assign", assign, draft.Tag);
        var problem = await AssertProblem(offer, HttpStatusCode.Conflict, "task_scope_changed");
        AssertMeasurementIssue(Assert.Single(problem.GetProperty("issues").EnumerateArray()), "task", "taskId", "snapshot_outdated", null);
        Assert.Equal(0, await CountHolds(db, scenario.ProjectId));
    }

    [Fact]
    public async Task PM11PendingReviewBlocksDuplicateMeasurementButExplicitReverificationIsEligible()
    {
        await using var db = fixture.CreateDbContext();
        var scenario = await Seed(db);
        var section = await db.RoadSectionVersions.SingleAsync(x => x.RoadSectionId == scenario.SectionIds[0]);
        var defect = MeasurementDefect(scenario.ProjectId, section.Id);
        db.Add(defect);
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, scenario.Manager.Email!);
        var revision = await PublishPolicy(pm, scenario.ProjectId);
        var now = DateTimeOffset.UtcNow;
        var input = new CrewTaskDraftInput("MEASURE", scenario.RouteId, [defect.Id], [], now.AddHours(4));
        var prior = await Draft(pm, scenario.Tasks, input);
        var duplicate = await Draft(pm, scenario.Tasks, input);
        var assign = new CrewTaskAssignInput(scenario.CrewA.Id, revision);
        using var offer = await Post(pm, scenario.Tasks + $"/{prior.Id}/assign", assign, prior.Tag);
        var assignment = (await Body(offer, HttpStatusCode.OK)).GetProperty("assignmentId").GetGuid();
        var result = Guid.NewGuid();
        var resultJson = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskResults
                (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,Kind,ResultJson,State,ReceivedAt)
            VALUES ({result},{scenario.ProjectId},{prior.Id},{assignment},1,{Guid.NewGuid()},{new string('a', 64)},
                {defect.Id},'OBSERVATION',{resultJson},'PENDING_PM',{now})
            """);

        var url = $"/api/v1/projects/{scenario.ProjectId}/defects/worklist?routeId={scenario.RouteId}";
        var page = await pm.GetFromJsonAsync<JsonElement>(url);
        var row = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.False(row.GetProperty("canAssignMeasurement").GetBoolean());
        Assert.Equal("measurement_pending_review", row.GetProperty("measurementBlockReason").GetString());
        using var newDraft = await Post(pm, scenario.Tasks, input);
        var createProblem = await AssertProblem(newDraft, HttpStatusCode.UnprocessableEntity, "invalid_scope");
        AssertMeasurementIssue(Assert.Single(createProblem.GetProperty("issues").EnumerateArray()),
            "defects", "defectIds", "measurement_pending_review", defect.Id);
        using var duplicateOffer = await Post(pm, scenario.Tasks + $"/{duplicate.Id}/assign", assign, duplicate.Tag);
        var assignProblem = await AssertProblem(duplicateOffer, HttpStatusCode.Conflict, "task_scope_changed");
        AssertMeasurementIssue(Assert.Single(assignProblem.GetProperty("issues").EnumerateArray()),
            "defects", "defectIds", "measurement_pending_review", defect.Id);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskResults SET State='VERIFICATION_REQUIRED' WHERE Id={result} AND ProjectId={scenario.ProjectId}
            """);
        page = await pm.GetFromJsonAsync<JsonElement>(url);
        Assert.True(Assert.Single(page.GetProperty("items").EnumerateArray()).GetProperty("canAssignMeasurement").GetBoolean());
    }

    private static void AssertMeasurementIssue(JsonElement issue, string section, string field, string reason, Guid? defectId)
    {
        Assert.Equal(section, issue.GetProperty("section").GetString());
        Assert.Equal(field, issue.GetProperty("field").GetString());
        Assert.Equal(reason, issue.GetProperty("reason").GetString());
        if (defectId.HasValue)
            Assert.Equal(defectId.Value, issue.GetProperty("defectId").GetGuid());
    }

    private static Defect MeasurementDefect(Guid project, Guid section, DefectStatus state = DefectStatus.Verified, string code = "POTHOLE") =>
        Defect.Create(Guid.NewGuid(), project, section, null, code, null, DefectSeverity.Low, state,
            MeasurementGeometry(106.7005), DateTimeOffset.UtcNow);

    private static NetTopologySuite.Geometries.Point MeasurementGeometry(double longitude) =>
        new(Wgs84MetricProjection.Project(longitude, 10.77, 32648)!) { SRID = 32648 };
}
