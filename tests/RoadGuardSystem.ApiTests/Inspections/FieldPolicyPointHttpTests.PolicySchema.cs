using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    private async Task<(GenuineProtectedSource.Source Source, Guid Task, Guid SetId, RepairPolicyRevision Policy)>
        PrepareConditionalPolicyTaskAsync(AuthenticationWebApplicationFactory factory, RoadGuardDbContext db,
            HttpClient pm, GenuineProtectedSource.Source source)
    {
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        var defectType = await db.Defects.Where(x => x.Id == source.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        var prefix = $"/api/v1/projects/{source.Project}";
        using var draft = await Post(pm, prefix + "/repair-policies/drafts",
            new RepairPolicyDefinitionInput(defectType, "schema-v1", [new("DepressionDepth", "mm", 0, 3)], ["DANGER"], "Policy schema test"));
        var draftBody = await Body(draft, HttpStatusCode.Created);
        var draftId = draftBody.GetProperty("id").GetGuid();
        using var publishedPolicy = await Post(pm, prefix + $"/repair-policies/drafts/{draftId}/publish",
            new RepairPolicyReasonInput("Publish policy schema test"), draft.Headers.ETag!.Tag);
        await Body(publishedPolicy, HttpStatusCode.Created);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        var setId = Guid.NewGuid();
        using (var published = await Post(pm, prefix + "/field-policy-sets", new
        {
            originId = setId,
            name = "Crew policy schema",
            rules = new[] { new FieldPolicySetRule(policy.Id, source.Route, segment.Id, 1.2m, 1.6m, .2m, .6m) },
            effectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
            effectiveTo = DateTimeOffset.UtcNow.AddHours(3)
        }))
            await Body(published, HttpStatusCode.Created);

        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        using var created = await Post(pm, prefix + "/field-inspection-tasks", new
        {
            defectId = source.Defect,
            defectVersion,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 1,
            measurementScope = $$"""{"physicalRoadId":"{{source.Road}}","routeVersionId":"{{source.Route}}","segmentSetId":"{{source.Set}}","segmentId":"{{segment.Id}}","fromMeters":1.2,"toMeters":1.6,"offsetFromMeters":0.2,"offsetToMeters":0.6}""",
            assignedToUserId = source.Crew,
            dueAt = DateTimeOffset.UtcNow.AddHours(2),
            measurementExecutionMode = FieldPolicyPointRules.ConditionalRepair,
            policySetRevisionId = setId
        });
        var task = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        return (source, task, setId, policy);
    }

    [Fact]
    public async Task ConditionalPointReceiptIncludesPublishedPolicySchema()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, source.Pm);
        var setup = await PrepareConditionalPolicyTaskAsync(factory, db, pm, source);
        using var crew = await Login(factory, setup.Source.Crew);
        var prefix = $"/api/v1/projects/{setup.Source.Project}";
        using var taskRead = await crew.GetAsync(prefix + $"/field-inspection-tasks/{setup.Task}");
        await Body(taskRead, HttpStatusCode.OK);
        using var accepted = await Post(crew, prefix + $"/field-inspection-tasks/{setup.Task}/accept",
            new { reason = "Policy schema test" }, taskRead.Headers.ETag!.Tag);
        await Body(accepted, HttpStatusCode.Created);
        using var started = await Post(crew, prefix + $"/field-inspection-tasks/{setup.Task}/start",
            new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, accepted.Headers.ETag!.Tag);
        await Body(started, HttpStatusCode.Created);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x =>
            x.FieldInspectionTaskId == setup.Task && x.Status == FieldInspectionAssignmentStatus.Active);
        using var parent = await crew.GetAsync(prefix + $"/field-inspection-tasks/{setup.Task}");
        using var record = await Post(crew, prefix + $"/field-inspection-tasks/{setup.Task}/repair-points", new
        {
            clientObservationId = Guid.NewGuid(),
            assignmentId = assignment.Id,
            flowVersion = 3,
            subjectKind = FieldPolicyPointRules.AssignedDefect
        }, parent.Headers.ETag!.Tag);
        var point = await Body(record, HttpStatusCode.Created);
        Assert.Equal(FieldPolicyPointRules.ConditionalRepair, point.GetProperty("assignmentMode").GetString());
        Assert.Equal(setup.SetId, point.GetProperty("policySetRevisionId").GetGuid());
        var schema = point.GetProperty("policy");
        Assert.Equal(setup.SetId, schema.GetProperty("policySetRevisionId").GetGuid());
        Assert.Equal(setup.Policy.DefectTypeCode, schema.GetProperty("defectTypeCode").GetString());
        Assert.Equal(setup.Policy.ChecklistVersion, schema.GetProperty("checklistVersion").GetString());
        var measurement = Assert.Single(schema.GetProperty("measurements").EnumerateArray());
        Assert.Equal(setup.Policy.Measurements[0].Code, measurement.GetProperty("code").GetString());
        Assert.Equal(setup.Policy.Measurements[0].Unit, measurement.GetProperty("unit").GetString());
        Assert.Equal(setup.Policy.Measurements[0].Minimum, measurement.GetProperty("minimum").GetDecimal());
        Assert.Equal(setup.Policy.Measurements[0].Maximum, measurement.GetProperty("maximum").GetDecimal());
        Assert.Equal(setup.Policy.StopConditions[0], Assert.Single(schema.GetProperty("stopConditions").EnumerateArray()).GetString());
    }

}
