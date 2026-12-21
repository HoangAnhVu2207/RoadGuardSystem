using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;
using Xunit;
namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class DefectGroupHttpTests
{
    private sealed record Point(Guid Id, string Version);
    private sealed record Journey(Guid Pm, string Email, Guid Crew, string CrewEmail, Guid Other, string OtherEmail,
        Guid Reporter, Guid Project, Guid Route, Guid Set, List<Point> Points);
    private async Task<Journey> SeedJourney()
    {
        var pm = await sql.CreateUserAsync($"batch-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"batch-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"batch-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"batch-source-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await H3FieldInspectionWorkflowHttpTests.Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        var journey = new Journey(pm.Id, AuthenticationSqlServerFixture.EmailFor(pm.UserName!), crew.Id,
            AuthenticationSqlServerFixture.EmailFor(crew.UserName!), other.Id, AuthenticationSqlServerFixture.EmailFor(other.UserName!),
            reporter.Id, scope.Project, scope.Route, scope.Set, [new(scope.Defect, scope.Version)]);
        for (var i = 0; i < 4; i++) journey.Points.Add(await AddPoint(journey));
        return journey;
    }
    private async Task<Point> AddPoint(Journey j)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var type = await db.Defects.Where(x => x.Id == j.Points[0].Id).Select(x => x.DefectTypeCode).SingleAsync();
        var file = StoredFile.Create(Guid.NewGuid(), "group-test/" + Guid.NewGuid().ToString("N"), "source.jpg", "image/jpeg", 4,
            new string('b', 64), j.Reporter, now, null);
        db.AddRange(file, FileScope.CreatePrivate(Guid.NewGuid(), file.Id, j.Reporter, now));
        await db.SaveChangesAsync();
        var report = Report.Create(Guid.NewGuid(), j.Reporter, "Independent group test report", now,
            [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, "fixture-version", j.Reporter)]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        incident.Triage(j.Project, CaseVerificationMethod.ExistingEvidence, "test source", now);
        db.AddRange(report, incident);
        db.Add(new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var facts = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id, "fixture-source"), j.Project, "fixture-geometry");
        var accepted = await new CandidateDecisionRepository(db).SaveAcceptedAsync(j.Pm, facts, CandidateDecisionKind.KeepNew,
            CandidateClassification.Create(j.Route, type, null, DefectSeverity.Low, null), null, null, null, "PM keep-new", null, default);
        var version = await db.Defects.Where(x => x.Id == accepted.DefectId).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync();
        return new(accepted.DefectId!.Value, Convert.ToBase64String(version));
    }
    private AuthenticationWebApplicationFactory GroupFactory(Action<IServiceCollection>? extra = null)
        => new(sql.ConnectionString, configureTestServices: services =>
        {
            services.AddScoped(provider => new RoadGuardSystem.Services.Implementations.Inspections.DefectGroupService(
                provider.GetRequiredService<IDefectGroupRepository>(),
                provider.GetRequiredService<RoadGuardSystem.Services.Authorization.IProjectScopeGuard>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?> { ["Features:DefectGroupsEnabled"] = "true" }).Build()));
            extra?.Invoke(services);
        });
    private static object GroupBody(IEnumerable<Point> points) => new { displayName = "A B C D", defects = points.Select(x => new { defectId = x.Id, defectVersion = x.Version }).ToArray() };
    private static MeasurementBatchInput BatchBody(Journey j, IEnumerable<Point> points, Guid? parent = null)
        => new(j.Crew, DateTimeOffset.UtcNow.AddDays(1), "Measure each point independently", points.Select(x =>
            new MeasurementBatchPointInput(x.Id, x.Version, null, "REPORTER", j.Route, j.Set, null, null,
                "PRE_MEASUREMENT", 4, "{}", null)).ToArray(), parent);
    private static async Task<string> Tag(HttpClient client, string path)
    { using var response = await client.GetAsync(path); Assert.Equal(HttpStatusCode.OK, response.StatusCode); return response.Headers.ETag!.Tag; }
    private static async Task<JsonElement> Created(HttpResponseMessage response)
    { using (response) { Assert.Equal(HttpStatusCode.Created, response.StatusCode); return await response.Content.ReadFromJsonAsync<JsonElement>(); } }

    [Fact]
    public async Task FourPointsSupplementRemovalReassignmentAndHistoryPreserveIndependentTasks()
    {
        var j = await SeedJourney();
        await using var factory = GroupFactory();
        using var client = await WebCookieTestClient.Login(factory, j.Email);
        var root = $"/api/v1/projects/{j.Project}/defect-groups";
        var group = await Created(await Post(client, root, GroupBody(j.Points.Take(4)), Guid.NewGuid().ToString()));
        var groupPath = root + "/" + group.GetProperty("id").GetGuid();
        var input = BatchBody(j, j.Points.Take(4));
        using var preview = await Post(client, groupPath + "/measurement-batches/preview", input, null, await Tag(client, groupPath));
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.All((await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items").EnumerateArray(), x => Assert.True(x.GetProperty("eligible").GetBoolean()));
        var batch = await Created(await Post(client, groupPath + "/measurement-batches", input, Guid.NewGuid().ToString(), await Tag(client, groupPath)));
        var batchId = batch.GetProperty("id").GetGuid();
        var originalIds = batch.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("fieldTaskId").GetGuid()).ToArray();
        Assert.Equal(4, originalIds.Distinct().Count());
        var batchPath = $"/api/v1/projects/{j.Project}/measurement-batches/{batchId}";
        await Created(await Post(client, groupPath + "/members", new { defects = new[] { new { defectId = j.Points[4].Id, defectVersion = j.Points[4].Version } } }, Guid.NewGuid().ToString(), await Tag(client, groupPath)));
        var supplementInput = BatchBody(j, j.Points.Skip(4), batchId);
        var supplement = await Created(await Post(client, groupPath + "/measurement-batches", supplementInput, Guid.NewGuid().ToString(), await Tag(client, groupPath)));
        Assert.Equal(batchId, supplement.GetProperty("parentBatchId").GetGuid());
        Assert.Single(supplement.GetProperty("items").EnumerateArray());
        await Created(await Post(client, groupPath + $"/members/{j.Points[0].Id}/remove", new { reason = "Remove only label membership" }, Guid.NewGuid().ToString(), await Tag(client, groupPath)));
        var retained = await client.GetFromJsonAsync<JsonElement>(batchPath);
        Assert.Equal(4, retained.GetProperty("progress").GetProperty("assignedCount").GetInt32());
        Assert.Equal(originalIds.Order(), retained.GetProperty("items").EnumerateArray().Select(x => x.GetProperty("fieldTaskId").GetGuid()).Order());
        using var close = await Post(client, groupPath + "/close", new { reason = "Still open" }, Guid.NewGuid().ToString(), await Tag(client, groupPath));
        Assert.Equal(HttpStatusCode.Conflict, close.StatusCode);
        var taskPath = $"/api/v1/projects/{j.Project}/field-inspection-tasks/{originalIds[0]}";
        await Created(await Post(client, taskPath + "/reassign", new { reason = "Replacement crew", assignedToUserId = j.Other }, Guid.NewGuid().ToString(), await Tag(client, taskPath)));
        using var crew = await WebCookieTestClient.Login(factory, j.CrewEmail);
        using var other = await WebCookieTestClient.Login(factory, j.OtherEmail);
        Assert.Equal(3, (await crew.GetFromJsonAsync<JsonElement>(batchPath)).GetProperty("items").GetArrayLength());
        Assert.Single((await other.GetFromJsonAsync<JsonElement>(batchPath)).GetProperty("items").EnumerateArray());
        Assert.Equal("VISIBLE_TASKS", (await other.GetFromJsonAsync<JsonElement>(batchPath)).GetProperty("progressScope").GetString());
        var measuredPath = $"/api/v1/projects/{j.Project}/field-inspection-tasks/{originalIds[1]}";
        await Created(await Post(crew, measuredPath + "/accept", new { reason = "Measure point" }, Guid.NewGuid().ToString(), await Tag(crew, measuredPath)));
        var start = await Created(await Post(crew, measuredPath + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, Guid.NewGuid().ToString(), await Tag(crew, measuredPath)));
        var submission = await Created(await Post(crew, measuredPath + "/submissions", new
        {
            originId = Guid.NewGuid(),
            startOriginId = start.GetProperty("id").GetGuid(),
            measurements = new[] { new { sampleId = "area", type = "Area", value = (decimal?)null, state = "UNKNOWN", unknownReason = "obscured", dimension = "AREA", unit = "m\u00b2", locationReason = "GPS unavailable", instrument = "gauge", method = "area" } },
            evidence = Array.Empty<object>(),
            locationProof = new { kind = "UNKNOWN" },
            captureType = "MEASUREMENT"
        }, Guid.NewGuid().ToString(), await Tag(crew, measuredPath)));
        Assert.Equal("INCOMPLETE", submission.GetProperty("readiness").GetString());
        await Created(await Post(client, measuredPath + "/reviews", new { submissionId = submission.GetProperty("id").GetGuid(), decision = "SUPPLEMENT", reason = "Need actual evidence" }, Guid.NewGuid().ToString(), await Tag(client, measuredPath)));
        var progress = (await client.GetFromJsonAsync<JsonElement>(batchPath)).GetProperty("progress");
        Assert.Equal(1, progress.GetProperty("submittedCount").GetInt32());
        Assert.Equal(1, progress.GetProperty("pmReviewedCount").GetInt32());
        Assert.Equal(1, progress.GetProperty("reworkCount").GetInt32());
        Assert.Equal(0, progress.GetProperty("completedCount").GetInt32());
        foreach (var id in originalIds)
        {
            var path = $"/api/v1/projects/{j.Project}/field-inspection-tasks/{id}";
            object action = id == originalIds[1]
                ? new { reason = "Controlled cancellation", handover = new { performedPortionState = "CAPTURED_INTAKE", summary = "Preserve captured intake", startOriginId = start.GetProperty("id").GetGuid(), submissionIds = new[] { submission.GetProperty("id").GetGuid() }, recipientUserId = (Guid?)null } }
                : new { reason = "Controlled cancellation" };
            await Created(await Post(client, path + "/cancel", action, Guid.NewGuid().ToString(), await Tag(client, path)));
        }
        retained = await client.GetFromJsonAsync<JsonElement>(batchPath);
        Assert.Equal(4, retained.GetProperty("progress").GetProperty("cancelledCount").GetInt32());
        Assert.Equal(0, retained.GetProperty("progress").GetProperty("completedCount").GetInt32());
        var history = await client.GetFromJsonAsync<JsonElement>(groupPath + "/history?limit=1");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        Assert.NotEqual(JsonValueKind.Null, history.GetProperty("nextCursor").ValueKind);
        Assert.NotEmpty((await client.GetFromJsonAsync<JsonElement>(batchPath + "/history")).GetProperty("items").EnumerateArray());
        await using var db = sql.CreateDbContext();
        Assert.Equal(5, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == j.Project));
        var exception = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE FROM MeasurementBatchItems WHERE BatchId={batchId}"));
        Assert.Equal(53290, exception.Number);
    }


    [Fact]
    public async Task ProjectRoleFeatureAndRouteScopeBoundariesAreEnforced()
    {
        var j = await SeedJourney();
        var outsider = await sql.CreateUserAsync($"outsider-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var sup = await sql.CreateUserAsync($"sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await using var factory = GroupFactory();
        using var client = await WebCookieTestClient.Login(factory, j.Email);
        var root = $"/api/v1/projects/{j.Project}/defect-groups";
        var group = await Created(await Post(client, root, GroupBody(j.Points.Take(1)), Guid.NewGuid().ToString()));
        var id = group.GetProperty("id").GetGuid();
        using var supervisor = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(sup.UserName!));
        Assert.Equal(HttpStatusCode.OK, (await supervisor.GetAsync(root + "/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(supervisor, root, GroupBody(j.Points), Guid.NewGuid().ToString())).StatusCode);
        using var otherPm = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(outsider.UserName!));
        Assert.Equal(HttpStatusCode.Forbidden, (await otherPm.GetAsync(root)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(otherPm, root, GroupBody(j.Points), Guid.NewGuid().ToString())).StatusCode);
        using var crew = await WebCookieTestClient.Login(factory, j.CrewEmail);
        Assert.Equal(HttpStatusCode.Forbidden, (await crew.GetAsync(root + "/" + id)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await supervisor.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/defect-groups/{id}")).StatusCode);
        var second = await H3FieldInspectionWorkflowHttpTests.Seed(sql, j.Pm, j.Crew, j.Other, j.Reporter);
        var wrongProjectBody = new { displayName = "Wrong project", defects = new[] { new { defectId = second.Defect, defectVersion = second.Version } } };
        Assert.Equal(HttpStatusCode.NotFound, (await Post(client, root, wrongProjectBody, Guid.NewGuid().ToString())).StatusCode);
        var secondRoot = $"/api/v1/projects/{second.Project}/defect-groups";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(secondRoot + "/" + id)).StatusCode);
        await using var disabledFactory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var disabled = await WebCookieTestClient.Login(disabledFactory, j.Email);
        Assert.Equal(HttpStatusCode.NotFound, (await disabled.GetAsync(root)).StatusCode);
        using var disabledResponse = await disabled.GetAsync(root);
        Assert.Equal("feature_disabled", (await disabledResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }


    [Fact]
    public async Task DispatchRechecksConflictAfterPreviewAndReportsExactPointWithoutPartialWrites()
    {
        var j = await SeedJourney();
        await using var factory = GroupFactory();
        using var client = await WebCookieTestClient.Login(factory, j.Email);
        var root = $"/api/v1/projects/{j.Project}/defect-groups";
        var group = await Created(await Post(client, root, GroupBody(j.Points.Take(4)), Guid.NewGuid().ToString()));
        var groupPath = root + "/" + group.GetProperty("id").GetGuid();
        var input = BatchBody(j, j.Points.Take(4));
        var etag = await Tag(client, groupPath);
        using var preview = await Post(client, groupPath + "/measurement-batches/preview", input, null, etag);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        var direct = await Created(await Post(client, $"/api/v1/projects/{j.Project}/field-inspection-tasks", input.Items[3].ToField(input), Guid.NewGuid().ToString()));
        using var failed = await Post(client, groupPath + "/measurement-batches", input, Guid.NewGuid().ToString(), etag);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        var problem = await failed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("field_task_already_open", problem.GetProperty("code").GetString());
        Assert.Equal(j.Points[3].Id, problem.GetProperty("details").GetProperty("defectId").GetGuid());
        await using var db = sql.CreateDbContext();
        Assert.Equal(1, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == j.Project));
        Assert.False(await db.Set<MeasurementBatch>().AnyAsync(x => x.ProjectId == j.Project));
        Assert.Equal(direct.GetProperty("id").GetGuid(), (await db.FieldInspectionTasks.SingleAsync(x => x.ProjectId == j.Project)).Id);
    }


    [Fact]
    public async Task ConcurrentDispatchWithSameKeyReturnsOneBatchAndFourTasks()
    {
        var j = await SeedJourney();
        await using var factory = GroupFactory();
        using var client = await WebCookieTestClient.Login(factory, j.Email);
        var root = $"/api/v1/projects/{j.Project}/defect-groups";
        var group = await Created(await Post(client, root, GroupBody(j.Points.Take(4)), Guid.NewGuid().ToString()));
        var groupPath = root + "/" + group.GetProperty("id").GetGuid();
        var etag = await Tag(client, groupPath);
        var body = BatchBody(j, j.Points.Take(4));
        var key = Guid.NewGuid().ToString();
        var responses = await Task.WhenAll(Post(client, groupPath + "/measurement-batches", body, key, etag),
            Post(client, groupPath + "/measurement-batches", body, key, etag));
        var ids = new List<Guid>();
        Assert.Single(responses.Where(x => x.StatusCode == HttpStatusCode.Created));
        Assert.Single(responses.Where(x => x.StatusCode == HttpStatusCode.OK));
        foreach (var response in responses)
        {
            using (response) ids.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        }
        Assert.Single(ids.Distinct());
        await using var db = sql.CreateDbContext();
        Assert.Equal(1, await db.Set<MeasurementBatch>().CountAsync(x => x.ProjectId == j.Project));
        Assert.Equal(4, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == j.Project));
    }

    private sealed class FaultAfterFirstSave(IFieldInspectionWorkflowRepository inner) : IFieldInspectionWorkflowRepository
    {
        public int Saved { get; private set; }
        public Task<FieldWorkflowResultFact> ExecuteAsync(FieldWorkflowCommand command, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
            => inner.ExecuteAsync(command, projectGuard, cancellationToken);
        public Task<FieldWorkflowResultFact> PreviewCreateInTransactionAsync(FieldWorkflowCommand command, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
            => inner.PreviewCreateInTransactionAsync(command, projectGuard, cancellationToken);
        public async Task<FieldWorkflowResultFact> ApplyInTransactionAsync(FieldWorkflowCommand command, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
        {
            var result = await inner.ApplyInTransactionAsync(command, projectGuard, cancellationToken);
            Saved++;
            if (Saved == 1) throw new FieldCoreRejectedException(new(409, "injected_after_field_save"));
            return result;
        }
        public Task<FieldCoreOutcome> ApplyInternalInTransactionAsync(FieldWorkflowCommand command, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken cancellationToken)
            => inner.ApplyInternalInTransactionAsync(command, projectGuard, cancellationToken);
    }
    [Fact]
    public async Task FailureAfterRealTaskSaveRollsBackBatchTaskOutboxHistoryAndReceiptThenRetrySucceeds()
    {
        var j = await SeedJourney();
        FaultAfterFirstSave? fault = null;
        await using var failingFactory = GroupFactory(services =>
        {
            services.AddScoped<FieldInspectionWorkflowRepository>();
            services.RemoveAll<IFieldInspectionWorkflowRepository>();
            services.AddScoped<IFieldInspectionWorkflowRepository>(provider => fault = new(provider.GetRequiredService<FieldInspectionWorkflowRepository>()));
        });
        using var client = await WebCookieTestClient.Login(failingFactory, j.Email);
        var root = $"/api/v1/projects/{j.Project}/defect-groups";
        var group = await Created(await Post(client, root, GroupBody(j.Points.Take(4)), Guid.NewGuid().ToString()));
        var groupPath = root + "/" + group.GetProperty("id").GetGuid();
        var before = await Tag(client, groupPath);
        int outboxBefore;
        await using (var beforeDb = sql.CreateDbContext()) outboxBefore = await beforeDb.OutboxMessages.CountAsync();
        var key = Guid.NewGuid().ToString();
        var input = BatchBody(j, j.Points.Take(4));
        using var failed = await Post(client, groupPath + "/measurement-batches", input, key, before);
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Equal("injected_after_field_save", (await failed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(1, fault!.Saved);
        Assert.Equal(before, await Tag(client, groupPath));
        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(outboxBefore, await db.OutboxMessages.CountAsync());
            Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == j.Project));
            Assert.False(await db.Set<MeasurementBatch>().AnyAsync(x => x.ProjectId == j.Project));
            Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.ProjectId == j.Project && x.IdempotencyKey == key));
            Assert.Equal(1, await db.Set<DefectGroupHistory>().CountAsync(x => x.GroupId == group.GetProperty("id").GetGuid()));
        }
        await using var healthyFactory = GroupFactory();
        using var healthy = await WebCookieTestClient.Login(healthyFactory, j.Email);
        var batch = await Created(await Post(healthy, groupPath + "/measurement-batches", input, key, before));
        Assert.Equal(4, batch.GetProperty("items").GetArrayLength());
    }
}
