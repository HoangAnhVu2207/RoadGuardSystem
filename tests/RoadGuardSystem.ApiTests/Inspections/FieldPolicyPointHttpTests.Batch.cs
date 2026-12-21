using System.Net;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    private async Task<(Guid Id, string Version)> AddPolicyBatchDefect(GenuineProtectedSource.Source source)
    {
        await using var db = sql.CreateDbContext();
        var reporter = await sql.CreateUserAsync("policy-source-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Reporter);
        var now = DateTimeOffset.UtcNow;
        var type = await db.Defects.Where(x => x.Id == source.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        var file = StoredFile.Create(Guid.NewGuid(), "owned-policy-source/" + Guid.NewGuid(), "source.jpg", "image/jpeg", 4,
            new string('b', 64), reporter.Id, now, null);
        db.AddRange(file, FileScope.CreatePrivate(Guid.NewGuid(), file.Id, reporter.Id, now));
        await db.SaveChangesAsync();
        var report = Report.Create(Guid.NewGuid(), reporter.Id, "Owned accepted source for policy batch", now,
            [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, "fixture-version", reporter.Id)]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        incident.Triage(source.Project, CaseVerificationMethod.ExistingEvidence, "Controlled accepted test source", now);
        db.AddRange(report, incident);
        db.Add(new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var facts = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id, "fixture-source"),
            source.Project, "fixture-geometry");
        var accepted = await new CandidateDecisionRepository(db).SaveAcceptedAsync(source.Pm, facts, CandidateDecisionKind.KeepNew,
            CandidateClassification.Create(source.Route, type, null, DefectSeverity.Low, null), null, null, null, "Actual PM source decision", null, default);
        var version = await db.Defects.Where(x => x.Id == accepted.DefectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync();
        return (accepted.DefectId!.Value, Convert.ToBase64String(version));
    }

    [Fact]
    public async Task MeasurementBatchKeepsEachIntentAndSupplementWhileConditionalWithoutPolicyIsAtomic()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, source.Pm); using var crew = await Login(factory, source.Crew);
        var config = factory.Services.GetRequiredService<IConfiguration>();
        config["Features:DefectGroupsEnabled"] = "true"; config["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        var firstVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var second = await AddPolicyBatchDefect(source);
        var root = $"/api/v1/projects/{source.Project}/defect-groups";
        using var created = await Post(pm, root, new
        {
            displayName = "Two accepted measured subjects",
            defects = new[] { new { defectId = source.Defect, defectVersion = firstVersion }, new { defectId = second.Id, defectVersion = second.Version } }
        });
        var group = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var path = root + "/" + group;
        object Item(Guid id, string version) => new
        {
            defectId = id,
            defectVersion = version,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 1,
            measurementScope = "{}"
        };
        var items = new[] { Item(source.Defect, firstVersion), Item(second.Id, second.Version) };
        object Request(string mode, object[] selected, Guid? parent = null) => new
        {
            assignedToUserId = source.Crew,
            dueAt = DateTimeOffset.UtcNow.AddHours(2),
            items = selected,
            measurementExecutionMode = mode,
            parentBatchId = parent
        };
        using var denied = await Post(pm, path + "/measurement-batches",
            Request(FieldPolicyPointRules.ConditionalRepair, items), created.Headers.ETag!.Tag);
        await Body(denied, HttpStatusCode.Conflict);
        Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == source.Project));
        var key = Guid.NewGuid().ToString();
        var body = Request(FieldPolicyPointRules.MeasureOnly, items);
        using var batchCreated = await Post(pm, path + "/measurement-batches", body, created.Headers.ETag!.Tag, key);
        var batch = await Body(batchCreated, HttpStatusCode.Created);
        var batchId = batch.GetProperty("id").GetGuid();
        Assert.Equal(2, batch.GetProperty("items").GetArrayLength());
        Assert.All(batch.GetProperty("items").EnumerateArray(), x =>
            Assert.Equal(FieldPolicyPointRules.MeasureOnly, x.GetProperty("measurementExecutionMode").GetString()));
        using var replay = await Post(pm, path + "/measurement-batches", body, created.Headers.ETag!.Tag, key);
        var replayBody = await Body(replay, HttpStatusCode.OK);
        Assert.Equal(batchId, replayBody.GetProperty("id").GetGuid());
        using var crewBatch = await crew.GetAsync($"/api/v1/projects/{source.Project}/measurement-batches/{batchId}");
        Assert.Equal(2, (await Body(crewBatch, HttpStatusCode.OK)).GetProperty("items").GetArrayLength());
        var third = await AddPolicyBatchDefect(source);
        using var currentGroup = await pm.GetAsync(path); await Body(currentGroup, HttpStatusCode.OK);
        using var added = await Post(pm, path + "/members", new
        { defects = new[] { new { defectId = third.Id, defectVersion = third.Version } } }, currentGroup.Headers.ETag!.Tag);
        await Body(added, HttpStatusCode.Created);
        using var newGroup = await pm.GetAsync(path); await Body(newGroup, HttpStatusCode.OK);
        using var supplement = await Post(pm, path + "/measurement-batches",
            Request(FieldPolicyPointRules.MeasureOnly, [Item(third.Id, third.Version)], batchId), newGroup.Headers.ETag!.Tag);
        var supplementary = await Body(supplement, HttpStatusCode.Created);
        Assert.Equal(batchId, supplementary.GetProperty("parentBatchId").GetGuid());
        Assert.Single(supplementary.GetProperty("items").EnumerateArray());
        Assert.Equal(3, await db.Set<FieldPolicyTaskIntent>().CountAsync(x => x.ProjectId == source.Project));
        Assert.False(await db.Set<FieldPolicyPointExecution>().AnyAsync(x => x.ProjectId == source.Project));
    }
}
