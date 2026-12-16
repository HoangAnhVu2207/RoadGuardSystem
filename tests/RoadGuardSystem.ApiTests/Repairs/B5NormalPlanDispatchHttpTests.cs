using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Inspections;
using RoadGuardSystem.ApiTests.Offline;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Spatial;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Repairs;

public sealed class B5NormalPlanDispatchHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task SupervisorConfirmsFastTrackOnlyWithoutAssigningCrewOrReleasingTheRoute()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        var schema = await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-WEB-PM-06.schema.sql"));
        await db.Database.ExecuteSqlRawAsync(schema);
        await db.Database.ExecuteSqlRawAsync(schema);
        var result = Guid.NewGuid();
        var secondResult = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var resultJson = JsonSerializer.Serialize(new { }, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.CrewTaskRouteHolds WHERE TaskId={seed.Fields.Task};
            UPDATE dbo.CrewTasks SET RouteId={seed.Route} WHERE Id={seed.Fields.Task};
            INSERT dbo.CrewTaskRouteHolds (ProjectId,RouteId,TaskId) VALUES ({seed.Project},{seed.Route},{seed.Fields.Task});
            INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,
                DefectId,PointId,Kind,ResultJson,State,ReceivedAt)
            VALUES ({result},{seed.Project},{seed.Fields.Task},{seed.Fields.Capture.AssignmentId},1,{Guid.NewGuid()},
                {new string('a', 64)},{seed.Defects[0]},{Guid.NewGuid()},'FAST_TRACK',{resultJson},'ACCEPTED',{now}),
                ({secondResult},{seed.Project},{seed.Fields.Task},{seed.Fields.Capture.AssignmentId},1,{Guid.NewGuid()},
                {new string('b', 64)},{seed.Defects[0]},{Guid.NewGuid()},'FAST_TRACK',{resultJson},'ACCEPTED',{now});
            """);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        var payload = new { routeId = seed.Route, items = Array.Empty<object>(), fastTrackResultIds = new[] { result } };
        using var draft = await PostAsync(pm, seed.Path + "/submissions", payload);
        var draftData = await ReadAsync(draft, HttpStatusCode.Created);
        using var withdrawal = await PostAsync(pm, seed.Path + $"/{draftData.GetProperty("packageId").GetGuid()}/withdraw",
            new { planRevisionId = draftData.GetProperty("planRevisionId").GetGuid(), reason = "Prepare an updated submission" }, Tag(draft));
        Assert.Equal("WITHDRAWN", (await ReadAsync(withdrawal, HttpStatusCode.OK)).GetProperty("state").GetString());
        var competingSubmissions = await Task.WhenAll(
            PostAsync(pm, seed.Path + "/submissions", payload),
            PostAsync(pm, seed.Path + "/submissions", payload));
        using var submission = Assert.Single(competingSubmissions, response => response.StatusCode == HttpStatusCode.Created);
        using var duplicate = Assert.Single(competingSubmissions, response => response != submission);
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "result_not_ready");
        var plan = await ReadAsync(submission, HttpStatusCode.Created);
        var packageId = plan.GetProperty("packageId").GetGuid();
        var planRevisionId = plan.GetProperty("planRevisionId").GetGuid();
        var path = seed.Path + $"/{packageId}";
        using var secondForSameDefect = await PostAsync(pm, seed.Path + "/submissions", payload with
        {
            fastTrackResultIds = new[] { secondResult }
        });
        await AssertProblemAsync(secondForSameDefect, HttpStatusCode.Conflict, "result_not_ready");
        using var overlappingNormal = await PostAsync(pm, seed.Path + "/submissions", Draft(seed, defects: [seed.Defects[0]]));
        await AssertProblemAsync(overlappingNormal, HttpStatusCode.Conflict, "result_not_ready");
        using var detail = await supervisor.GetAsync(path);
        var review = await ReadAsync(detail, HttpStatusCode.OK);
        Assert.Equal("FAST_TRACK_ONLY", review.GetProperty("kind").GetString());
        Assert.True(review.GetProperty("canConfirm").GetBoolean());
        using var planDecision = await PostAsync(supervisor, path + "/decision",
            new { planRevisionId, items = Array.Empty<object>() }, Tag(detail));
        await AssertProblemAsync(planDecision, HttpStatusCode.Conflict, "plan_revision_conflict");
        using var unauthorized = await PostAsync(pm, path + "/final-confirmation", new { planRevisionId }, Tag(detail));
        Assert.Equal(HttpStatusCode.Forbidden, unauthorized.StatusCode);
        using var unexpectedRound = await PostAsync(supervisor, path + "/final-confirmation", new { planRevisionId, round = 1 }, Tag(detail));
        await AssertProblemAsync(unexpectedRound, HttpStatusCode.UnprocessableEntity, "plan_invalid");
        var key = Guid.NewGuid();
        using var confirmation = await PostAsync(supervisor, path + "/final-confirmation", new { planRevisionId }, Tag(detail), key);
        var closed = await ReadAsync(confirmation, HttpStatusCode.OK);
        Assert.Equal("CLOSED", closed.GetProperty("state").GetString());
        Assert.False(closed.GetProperty("routeReleased").GetBoolean());
        using var retry = await PostAsync(supervisor, path + "/final-confirmation", new { planRevisionId }, Tag(detail), key);
        Assert.Equal(closed.GetRawText(), (await ReadAsync(retry, HttpStatusCode.OK)).GetRawText());
        using var afterClose = await PostAsync(pm, seed.Path + "/submissions", payload);
        await AssertProblemAsync(afterClose, HttpStatusCode.Conflict, "result_not_ready");
        Assert.False(await db.Database.SqlQuery<Guid>($"""
            SELECT TaskId AS [Value] FROM dbo.NormalRepairPackages WHERE Id={packageId} AND TaskId IS NOT NULL
            """).AnyAsync());
        Assert.True(await db.Database.SqlQuery<Guid>($"""
            SELECT TaskId AS [Value] FROM dbo.CrewTaskRouteHolds
            WHERE ProjectId={seed.Project} AND RouteId={seed.Route} AND TaskId={seed.Fields.Task}
            """).AnyAsync());
    }

    [Fact]
    public async Task SupervisorReturnsTheWholePlanAndOnlyOneFullSuccessorCanBeSubmitted()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        var initial = Draft(seed);
        using var denied = await PostAsync(supervisor, seed.Path + "/submissions", initial);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var key = Guid.NewGuid();
        using var submitted = await PostAsync(pm, seed.Path + "/submissions", initial, key: key);
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        var packageId = plan.GetProperty("packageId").GetGuid();
        var revisionId = plan.GetProperty("planRevisionId").GetGuid();
        var path = seed.Path + $"/{packageId}";
        var version = Convert.ToBase64String(db.Entry(seed.Rows[0]).Property<byte[]>("RowVersion").CurrentValue!);
        var legacyScope = new RepairActualScopeInput(seed.Sections[0].Id, seed.Sections[0].VersionId, null, null, null, 1, 2, -1, 1);
        using var legacy = await PostAsync(pm, seed.Path, new RepairPackageCreateInput(seed.Defects[0], version,
            [new("FORMAL_REPAIR", true, legacyScope, "Formal repair")], "Create formal work"), $"\"{version}\"");
        await AssertProblemAsync(legacy, HttpStatusCode.Conflict, "normal_package_managed");
        using var duplicate = await PostAsync(pm, seed.Path + "/submissions", initial);
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "result_not_ready");
        using var replayed = await PostAsync(pm, seed.Path + "/submissions", initial, key: key);
        Assert.Equal(packageId, (await ReadAsync(replayed, HttpStatusCode.Created)).GetProperty("packageId").GetGuid());

        using var detail = await supervisor.GetAsync(path);
        var first = await ReadAsync(detail, HttpStatusCode.OK);
        Assert.Equal(2, first.GetProperty("items").GetArrayLength());
        using var incomplete = await PostAsync(supervisor, path + "/decision",
            new { planRevisionId = revisionId, items = new[] { new { defectId = seed.Defects[0], decision = "PASS", reason = (string?)null } } }, Tag(detail));
        await AssertProblemAsync(incomplete, HttpStatusCode.UnprocessableEntity, "plan_invalid");
        using var returned = await PostAsync(supervisor, path + "/decision", new
        {
            planRevisionId = revisionId,
            items = seed.Defects.Select((defectId, index) => new { defectId, decision = index == 0 ? "PASS" : "RETURN", reason = index == 0 ? null : "Clarify joint treatment" })
        }, Tag(detail));
        Assert.Equal("RETURNED", (await ReadAsync(returned, HttpStatusCode.OK)).GetProperty("state").GetString());

        using var partial = await PostAsync(pm, seed.Path + "/submissions", Draft(seed, revisionId, seed.Defects[..1]));
        await AssertProblemAsync(partial, HttpStatusCode.UnprocessableEntity, "plan_invalid");
        var successor = Draft(seed, revisionId);
        var retryPath = seed.Path + "/submissions";
        var replies = await Task.WhenAll(PostAsync(pm, retryPath, successor), PostAsync(pm, retryPath, successor));
        using var accepted = Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.Created);
        using var conflict = Assert.Single(replies, reply => reply.StatusCode == HttpStatusCode.Conflict);
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "plan_revision_conflict");
        var latest = await ReadAsync(accepted, HttpStatusCode.Created);
        Assert.Equal(packageId, latest.GetProperty("packageId").GetGuid());
        Assert.NotEqual(revisionId, latest.GetProperty("planRevisionId").GetGuid());
        using var listResponse = await supervisor.GetAsync(seed.Path + "/submissions?limit=1");
        Assert.Equal(packageId, (await ReadAsync(listResponse, HttpStatusCode.OK)).GetProperty("items")[0].GetProperty("packageId").GetGuid());
    }

    [Theory]
    [InlineData("SUBMITTED")]
    [InlineData("RETURNED")]
    [InlineData("APPROVED")]
    public async Task WithdrawalReleasesAllUnassignedDefectsAndKeepsTheOldPlan(string state)
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var sup = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        using var submitted = await PostAsync(pm, seed.Path + "/submissions", Draft(seed));
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        var package = plan.GetProperty("packageId").GetGuid();
        var planRevisionId = plan.GetProperty("planRevisionId").GetGuid();
        var path = seed.Path + $"/{package}";
        var tag = Tag(submitted);
        if (state != "SUBMITTED")
        {
            using var decision = await PostAsync(sup, path + "/decision", new
            {
                planRevisionId,
                items = seed.Defects.Select(id => new
                {
                    defectId = id,
                    decision = state == "RETURNED" ? "RETURN" : "PASS",
                    reason = state == "RETURNED" ? "Adjust method" : null
                })
            }, tag);
            await ReadAsync(decision, HttpStatusCode.OK);
            tag = Tag(decision);
        }
        var body = new { planRevisionId, reason = "Scope needs revision" };
        using var forbidden = await PostAsync(sup, path + "/withdraw", body, tag);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        using var blank = await PostAsync(pm, path + "/withdraw", new { planRevisionId, reason = " " }, tag);
        await AssertProblemAsync(blank, HttpStatusCode.UnprocessableEntity, "reason_required");
        var key = Guid.NewGuid();
        using var ok = await PostAsync(pm, path + "/withdraw", body, tag, key);
        var withdrawn = await ReadAsync(ok, HttpStatusCode.OK);
        Assert.Equal("WITHDRAWN", withdrawn.GetProperty("state").GetString());
        using var replay = await PostAsync(pm, path + "/withdraw", body, tag, key);
        Assert.Equal(withdrawn.GetRawText(), (await ReadAsync(replay, HttpStatusCode.OK)).GetRawText());
        using var detail = await pm.GetAsync(path);
        var history = await ReadAsync(detail, HttpStatusCode.OK);
        Assert.Equal(2, history.GetProperty("items").GetArrayLength());
        Assert.Equal(body.reason, history.GetProperty("withdrawal").GetProperty("reason").GetString());
        using var renewed = await PostAsync(pm, seed.Path + "/submissions", Draft(seed));
        Assert.NotEqual(package, (await ReadAsync(renewed, HttpStatusCode.Created)).GetProperty("packageId").GetGuid());
    }

    [Fact]
    public async Task DispatchRejectsOneExpiredDefectSectionBeforeCreatingAnyTaskHoldOrPin()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        var expired = DateTimeOffset.UtcNow.AddHours(-1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRouteSections SET WarrantyEndsAt={expired}
            WHERE ProjectId={seed.Project} AND RouteId={seed.Route} AND Ordinal=1
            """);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        using var submitted = await PostAsync(pm, seed.Path + "/submissions", Draft(seed));
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        var package = plan.GetProperty("packageId").GetGuid();
        var revisionId = plan.GetProperty("planRevisionId").GetGuid();
        var path = seed.Path + $"/{package}";
        using var approved = await PostAsync(supervisor, path + "/decision", new
        {
            planRevisionId = revisionId,
            items = seed.Defects.Select(defectId => new { defectId, decision = "PASS", reason = (string?)null })
        }, Tag(submitted));
        await ReadAsync(approved, HttpStatusCode.OK);
        using var refused = await PostAsync(pm, path + "/dispatch", new
        {
            planRevisionId = revisionId,
            crewId = seed.Crew,
            expectedRevisionId = seed.Policy,
            endsAt = DateTimeOffset.UtcNow.AddDays(1)
        }, Tag(approved));
        await AssertProblemAsync(refused, HttpStatusCode.Conflict, "warranty_not_active");
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT (SELECT COUNT(*) FROM dbo.CrewTasks WHERE ProjectId={seed.Project} AND RouteId={seed.Route})
                + (SELECT COUNT(*) FROM dbo.CrewTaskRouteHolds WHERE ProjectId={seed.Project} AND RouteId={seed.Route})
                + (SELECT COUNT(*) FROM dbo.ProjectFastTrackPolicyPins p JOIN dbo.CrewTasks t ON t.Id=p.TaskId
                    WHERE t.ProjectId={seed.Project} AND t.RouteId={seed.Route}) AS [Value]
            """).SingleAsync());
    }

    [Fact]
    public async Task ConcurrentWithdrawalAndDispatchHaveExactlyOneWinner()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        var policy = seed.Policy;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ProjectFastTrackPolicyHeads (ProjectId, RevisionId) VALUES ({seed.Project}, {policy})
            """);
        foreach (var code in FixedDefectCatalog.Codes)
        {
            var rule = new ProjectFastTrackPolicyRule(code, code == "REPAIR_PATCH" ? "OBSERVE" : "NORMAL_ONLY");
            var definition = JsonSerializer.Serialize(rule, Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ProjectFastTrackPolicyRules (RevisionId, Code, Definition) VALUES ({policy}, {code}, {definition})
                """);
        }

        using var submitted = await PostAsync(pm, seed.Path + "/submissions", Draft(seed));
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        var packageId = plan.GetProperty("packageId").GetGuid();
        var revisionId = plan.GetProperty("planRevisionId").GetGuid();
        var packagePath = seed.Path + $"/{packageId}";
        using var approved = await PostAsync(supervisor, packagePath + "/decision", new
        {
            planRevisionId = revisionId,
            items = seed.Defects.Select(defectId => new { defectId, decision = "PASS", reason = (string?)null })
        }, Tag(submitted));
        await ReadAsync(approved, HttpStatusCode.OK);
        var endsAt = DateTimeOffset.UtcNow.AddDays(1);
        var tag = Tag(approved);
        var results = await Task.WhenAll(
            PostAsync(pm, packagePath + "/withdraw", new { planRevisionId = revisionId, reason = "Revise scope" }, tag),
            PostAsync(pm, packagePath + "/dispatch", new
            {
                planRevisionId = revisionId,
                crewId = seed.Crew,
                expectedRevisionId = policy,
                endsAt
            }, tag));
        using var winner = Assert.Single(results, r => r.IsSuccessStatusCode);
        using var loser = Assert.Single(results, r => !r.IsSuccessStatusCode);
        await AssertProblemAsync(loser, HttpStatusCode.PreconditionFailed, "concurrency_conflict");
        var dispatched = winner.StatusCode == HttpStatusCode.Created;
        using var detail = await pm.GetAsync(packagePath);
        Assert.Equal(dispatched ? "DISPATCHED" : "WITHDRAWN", (await ReadAsync(detail, HttpStatusCode.OK)).GetProperty("state").GetString());
        Assert.Equal(dispatched ? 1 : 0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId={seed.Project} AND RouteId={seed.Route}
            """).SingleAsync());
        Assert.Equal(dispatched ? seed.Defects.Length : 0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.NormalRepairClaims WHERE PackageId={packageId} AND ReleasedAt IS NULL
            """).SingleAsync());
    }

    [Fact]
    public async Task DispatchAtomicallyPinsOneTaskAndRoundAndReplaysTheOriginalReceipt()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        var policy = seed.Policy;
        await SeedPolicyHeadAsync(db, seed);

        var (roadId, sectionVersionId) = seed.Sections[0];
        var frameSource = JsonSerializer.SerializeToUtf8Bytes(new
        {
            routeVersionId = sectionVersionId,
            segmentSetId = (Guid?)null,
            layoutRevisionId = (Guid?)null,
            slabId = (string?)null,
            crsProfileRevisionId = (Guid?)null
        }, Json);
        var frame = "h4-frame-v1:" + Convert.ToHexString(SHA256.HashData(frameSource)).ToLowerInvariant();
        var obligation = RepairObligation.Create(Guid.NewGuid(), seed.Project, seed.Defects[0],
            RepairObligationKind.FormalRepair, true,
            RepairActualScope.Create(Guid.NewGuid(), roadId, frame, "Route test", 25, 80, -2, 2));
        db.Add(obligation);
        await db.SaveChangesAsync();

        using var submitted = await PostAsync(pm, seed.Path + "/submissions", Draft(seed));
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        var packageId = plan.GetProperty("packageId").GetGuid();
        var revisionId = plan.GetProperty("planRevisionId").GetGuid();
        var packagePath = seed.Path + $"/{packageId}";
        using var approved = await PostAsync(supervisor, packagePath + "/decision", new
        {
            planRevisionId = revisionId,
            items = seed.Defects.Select(defectId => new { defectId, decision = "PASS", reason = (string?)null })
        }, Tag(submitted));
        await ReadAsync(approved, HttpStatusCode.OK);
        var endsAt = DateTimeOffset.UtcNow.AddDays(1);
        using var stale = await PostAsync(pm, packagePath + "/dispatch", new
        {
            planRevisionId = revisionId,
            crewId = seed.Crew,
            expectedRevisionId = Guid.NewGuid(),
            endsAt
        }, Tag(approved));
        await AssertProblemAsync(stale, HttpStatusCode.Conflict, "stale_policy");
        Assert.False(await db.Database.SqlQuery<Guid>($"""
            SELECT Id AS [Value] FROM dbo.CrewTasks WHERE ProjectId={seed.Project} AND RouteId={seed.Route}
            """).AnyAsync());

        var payload = new { planRevisionId = revisionId, crewId = seed.Crew, expectedRevisionId = policy, endsAt };
        var key = Guid.NewGuid();
        using var sent = await PostAsync(pm, packagePath + "/dispatch", payload, Tag(approved), key);
        var task = await ReadAsync(sent, HttpStatusCode.Created);
        var taskId = task.GetProperty("taskId").GetGuid();
        Assert.Equal(obligation.Id, await db.Database.SqlQuery<Guid>($"""
            SELECT ObligationId AS [Value] FROM dbo.NormalRepairObligationLinks
            WHERE PackageId={packageId} AND DefectId={obligation.DefectId}
            """).SingleAsync());
        Assert.Equal(packageId, task.GetProperty("packageId").GetGuid());
        Assert.Equal(policy, task.GetProperty("revisionId").GetGuid());
        Assert.Equal("OFFERED", task.GetProperty("state").GetString());
        using var replay = await PostAsync(pm, packagePath + "/dispatch", payload, Tag(approved), key);
        Assert.True(replay.Headers.Contains("Idempotency-Replayed"));
        Assert.Equal(taskId, (await ReadAsync(replay, HttpStatusCode.Created)).GetProperty("taskId").GetGuid());
        using var detail = await pm.GetAsync(packagePath);
        Assert.Equal("DISPATCHED", (await ReadAsync(detail, HttpStatusCode.OK)).GetProperty("state").GetString());
        using var blocked = await PostAsync(pm, packagePath + "/withdraw",
            new { planRevisionId = revisionId, reason = "Already sent" }, Tag(detail));
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "plan_not_withdrawable");
        using var staleTag = await PostAsync(pm, packagePath + "/dispatch", payload, Tag(approved));
        await AssertProblemAsync(staleTag, HttpStatusCode.PreconditionFailed, "concurrency_conflict");
        Assert.Equal(taskId, await db.Database.SqlQuery<Guid>($"""
            SELECT t.Id AS [Value] FROM dbo.CrewTasks t
            JOIN dbo.CrewTaskRouteHolds h ON h.TaskId=t.Id AND h.ProjectId=t.ProjectId AND h.RouteId=t.RouteId
            JOIN dbo.ProjectFastTrackPolicyPins p ON p.TaskId=t.Id AND p.ProjectId=t.ProjectId AND p.RevisionId={policy}
            JOIN dbo.NormalRepairRounds r ON r.TaskId=t.Id AND r.Round=1 AND r.DueAt={endsAt}
            WHERE t.ProjectId={seed.Project} AND t.RouteId={seed.Route}
            """).SingleAsync());
        var planned = await db.Database.SqlQuery<Guid>($"""
            SELECT DefectId AS [Value] FROM dbo.NormalRepairRoundItems WHERE TaskId={taskId} AND Round=1 AND Kind='NORMAL'
            """).ToArrayAsync();
        Assert.Equal(seed.Defects.Order(), planned.Order());

        var oldDeadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET EndsAt={oldDeadline}, CreatedAt={oldDeadline.AddDays(-1)} WHERE Id={taskId};
            UPDATE dbo.NormalRepairRounds SET DueAt={oldDeadline} WHERE TaskId={taskId} AND Round=1;
            """);
        var newDeadline = DateTimeOffset.UtcNow.AddDays(2);
        using var deadline = await PostAsync(pm, $"/api/v1/projects/{seed.Project}/crew-tasks/{taskId}/deadline",
            new { endsAt = newDeadline, reason = "Earlier offer expired" }, Tag(sent));
        var extended = await ReadAsync(deadline, HttpStatusCode.OK);
        Assert.Equal(newDeadline, extended.GetProperty("endsAt").GetDateTimeOffset());
        Assert.Equal(policy, extended.GetProperty("revisionId").GetGuid());
        Assert.Equal(0, extended.GetProperty("transferCount").GetInt32());
        Assert.Equal(newDeadline, await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT r.DueAt AS [Value] FROM dbo.NormalRepairRounds r
            JOIN dbo.CrewTaskRouteHolds h ON h.TaskId=r.TaskId
            WHERE r.TaskId={taskId} AND r.Round=1
            """).SingleAsync());
    }

    [Fact]
    public async Task ARejectedLocalFastTrackResultBecomesOneNormalPlanDefectWithItsSources()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        var fixture = seed.Fields;
        var route = await CrewTaskRouteResolver.ReadAsync(db, seed.Project, seed.Route, CancellationToken.None);
        Assert.NotNull(route);
        var now = DateTimeOffset.UtcNow;
        var task = fixture.Task;
        var result = Guid.NewGuid();
        var local = Guid.NewGuid();
        var defect = Guid.NewGuid();
        var point = Guid.NewGuid();
        var clientResult = Guid.NewGuid();
        var routeJson = JsonSerializer.Serialize(route, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.CrewTaskRouteHolds WHERE TaskId={task};
            UPDATE dbo.CrewTasks SET RouteId={seed.Route}, RouteSnapshot={routeJson} WHERE Id={task};
            INSERT dbo.CrewTaskLocalDefects (TaskId,AssignmentId,LocalDefectId,DefectId)
            VALUES ({task},{fixture.Capture.AssignmentId},{local},{defect});
            """);
        var photos = new List<CrewTaskEvidence>();
        var before = new List<object>();
        var after = new List<object>();
        for (var index = 0; index < 6; index++)
        {
            var input = fixture.Capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ClientResultId = clientResult,
                ChecksumSha256 = new string((char)('a' + index), 64),
                Purpose = index < 3 ? "BEFORE" : "AFTER",
                CapturedAt = now.AddHours(index < 3 ? -2 : -1)
            };
            var photo = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, fixture, input,
                UploadSessionStatus.Verified, hasGps: index < 3);
            photos.Add(new(photo.FileId, input.OriginId));
            if (index < 3) before.Add(new { photo.FileId, photo.CaptureOriginId, photo.Capture });
            else after.Add(new { photo.FileId, photo.CaptureOriginId, photo.CapturedAt });
        }
        var payload = JsonSerializer.Serialize(new
        {
            code = "POTHOLE",
            point = new { latitude = 10.77, longitude = 106.701, accuracyMeters = 6, capturedAt = now.AddHours(-2) },
            before,
            after,
            evidenceRefs = photos
        }, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskResults (Id, ProjectId, TaskId, AssignmentId, Round, ClientResultId, PayloadHash, DefectId,
                LocalDefectId, PointId, Kind, ResultJson, State, ReceivedAt)
            VALUES ({result},{seed.Project},{task},{fixture.Capture.AssignmentId},1,{clientResult},{new string('f', 64)},{defect},
                {local},{point},'FAST_TRACK',{payload},'PENDING_PM',{now});
            """);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var review = await PostAsync(pm, $"/api/v1/projects/{seed.Project}/results/{result}/review",
            new { decision = "TO_NORMAL", severity = "MEDIUM", reason = "Needs NORMAL repair" }, "\"AAAAAAAAAAE=\"");
        Assert.Equal(defect, (await ReadAsync(review, HttpStatusCode.OK)).GetProperty("defectId").GetGuid());
        using var worklist = await pm.GetAsync($"/api/v1/projects/{seed.Project}/defects/worklist?routeId={seed.Route}");
        var queue = (await ReadAsync(worklist, HttpStatusCode.OK)).GetProperty("items").EnumerateArray();
        var queued = Assert.Single(queue, entry => entry.GetProperty("defectId").GetGuid() == defect);
        Assert.Equal(photos.Select(photo => photo.FileId).Order(), queued.GetProperty("photoFileIds").EnumerateArray()
            .Select(id => id.GetGuid()).Order());
        using var submitted = await PostAsync(pm, seed.Path + "/submissions", Draft(seed, defects: [defect]));
        var plan = await ReadAsync(submitted, HttpStatusCode.Created);
        using var detail = await pm.GetAsync(seed.Path + $"/{plan.GetProperty("packageId").GetGuid()}");
        var evidence = (await ReadAsync(detail, HttpStatusCode.OK)).GetProperty("evidenceRefs").EnumerateArray();
        Assert.Equal(photos.Select(photo => photo.SourceId).Order(), evidence.Select(source => source.GetProperty("sourceId").GetGuid()).Order());
        Assert.Equal(payload, await db.Database.SqlQuery<string>($"SELECT ResultJson AS [Value] FROM dbo.CrewTaskResults WHERE Id={result}")
            .SingleAsync());

        var retryBefore = new CrewResultPhotoInput[3];
        var retryAfter = new CrewResultPhotoInput[3];
        var nextResult = Guid.NewGuid();
        var start = now.AddHours(-1.5);
        var finish = start.AddMinutes(5);
        var capture = fixture.Capture;
        var method = new ProjectFastTrackPolicyMethod("PATCH", "Patch small pothole");
        var rule = new ProjectFastTrackPolicyRule("POTHOLE", "CONDITIONAL", CheckIds: ["SAFE"], MethodRef: method.Ref,
            MaxLengthMm: 500, MaxWidthMm: 500, MaxDepthMm: 50, MaxVolumeM3: "0.012500000");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.ProjectFastTrackPolicyRevisions SET Methods={JsonSerializer.Serialize(new[] { method }, Json)} WHERE Id={capture.RevisionId};
            INSERT dbo.ProjectFastTrackPolicyRules (RevisionId,Code,Definition)
            VALUES ({capture.RevisionId},'POTHOLE',{JsonSerializer.Serialize(rule, Json)});
            """);
        for (var index = 0; index < retryBefore.Length; index++)
        {
            retryBefore[index] = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, fixture, capture with
            {
                ClientResultId = nextResult,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                CapturedAt = start.AddSeconds(-index),
                ChecksumSha256 = new string((char)('1' + index), 64)
            }, UploadSessionStatus.Verified);
            retryAfter[index] = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, fixture, capture with
            {
                ClientResultId = nextResult,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                Purpose = "AFTER",
                CapturedAt = finish.AddSeconds(-index),
                ChecksumSha256 = new string((char)('4' + index), 64)
            }, UploadSessionStatus.Verified, hasGps: false);
        }
        using var crew = await CrewCaptureAdmissionHttpTests.LoginAsync(factory, fixture.CrewEmail);
        using var retry = await PostAsync(crew, $"/api/v1/projects/{seed.Project}/crew-tasks/{task}/result-batches", new
        {
            capture.AssignmentId,
            capture.DeviceId,
            capture.SnapshotId,
            capture.RevisionId,
            capture.TimeAnchorId,
            batchId = Guid.NewGuid(),
            entries = new[]
            {
                new { clientResultId = nextResult, kind = "FAST_TRACK", localDefectId = local, code = "POTHOLE",
                    point = retryBefore[0].Capture, before = retryBefore, after = retryAfter, performedAt = start, finishedAt = finish,
                    measurements = new { lengthMm = 200, widthMm = 100, depthMm = 10, checklist = new Dictionary<string, bool> { ["SAFE"] = true } } }
            }
        });
        var locked = (await ReadAsync(retry, HttpStatusCode.OK)).GetProperty("receipts")[0];
        Assert.Equal("REJECTED", locked.GetProperty("status").GetString());
        Assert.Equal("photo_set_locked", locked.GetProperty("code").GetString());
    }

    private static byte[] TestAfterJpeg(Guid origin)
    {
        var jpeg = Convert.FromBase64String(
            "/9j/4AAQSkZJRgABAgAAAQABAAD//gAQTGF2YzYzLjI0LjEwMAD/2wBDAAgEBAQEBAUFBQUFBQYGBgYGBgYGBgYHBwcICAgJCQgICAkJCQoKCgwMCwsODg4RERT/xABMAAEBAAAAAAAAAAAAAAAAAAAABwEBAQAAAAAAAAAAAAAAAAAABQcQAQAAAAAAAAAAAAAAAAAAAAARAQAAAAAAAAAAAAAAAAAAAAD/wAARCAAQABADASIAAhEAAxEA/9oADAMBAAIRAxEAPwCOAL+Kf//Z");
        // Use a legal JPEG comment segment to fill the seeded 1024-byte upload.
        var result = new byte[1024];
        var segmentLength = result.Length - jpeg.Length - 2;
        jpeg.AsSpan(0, 2).CopyTo(result);
        result[2] = 255;
        result[3] = 254;
        System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)segmentLength);
        System.Text.Encoding.ASCII.GetBytes("private test metadata").CopyTo(result, 6);
        origin.TryWriteBytes(result.AsSpan(40, 16));
        jpeg.AsSpan(2).CopyTo(result.AsSpan(4 + segmentLength));
        return result;
    }

    [Fact]
    public async Task MixedPackagePublishesOnlyAfterClosureAndOnlyToTheRelatedReports()
    {
        await using var db = sql.CreateDbContext();
        var seed = await SeedAsync(db);
        await SeedPolicyHeadAsync(db, seed);
        var firstDefect = seed.Defects[0];
        var now = DateTimeOffset.UtcNow;
        var reporterAccount = await sql.CreateUserAsync($"b5-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var otherAccount = await sql.CreateUserAsync($"b5-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var testPhotos = new Dictionary<Guid, byte[]>();
        var photoId = Guid.NewGuid();
        var reportFile = StoredFile.Create(photoId, $"uploads/{photoId:N}", "report.jpg",
            "image/jpeg", 16, CrewPreparationTestClient.Hash(photoId.ToByteArray()), reporterAccount.Id, now, null);
        var photoUpload = UploadSession.Create(Guid.NewGuid(), photoId, reporterAccount.Id, reportFile.StorageUri,
            "REPORT_PHOTO", reportFile.MimeType, 16, reportFile.Checksum, 1024, now.AddHours(1));
        db.Add(photoUpload);
        db.Entry(photoUpload).Property(u => u.Status).CurrentValue = UploadSessionStatus.Verified;
        var report = Report.Create(Guid.NewGuid(), reporterAccount.Id, "R17", now,
            [VerifiedEvidenceReference.Create(Guid.NewGuid(), reportFile.Id, "fixture-version", reporterAccount.Id)]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        incident.Triage(seed.Project, CaseVerificationMethod.ExistingEvidence, "Confirm source for the fixture", now);
        db.AddRange(reportFile, FileScope.CreatePrivate(Guid.NewGuid(), reportFile.Id, reporterAccount.Id, now), report, incident,
            new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.IncidentCases SET ActiveReportIdsJson={JsonSerializer.Serialize(new[] { report.Id })}, Revision=Revision+1 WHERE Id={incident.Id}
            """);
        var pmId = await db.Users.Where(user => user.Email == seed.PmEmail).Select(user => user.Id).SingleAsync();
        var defectVersion = await db.Defects.Where(row => row.Id == firstDefect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync();
        var source = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id,
            "fixture-source"), seed.Project, "fixture-geometry");
        await new CandidateDecisionRepository(db).SaveAcceptedAsync(pmId, source, CandidateDecisionKind.LinkExisting,
            null, firstDefect, Convert.ToBase64String(defectVersion), null, "Reporter source for the defect", null, default);

        var fastTrackDefect = Defect.Create(Guid.NewGuid(), seed.Project, seed.Sections[0].VersionId, null, "POTHOLE",
            null, DefectSeverity.Low, DefectStatus.Verified, seed.Rows[0].Geometry!.Copy(), now);
        db.Defects.Add(fastTrackDefect);
        await db.SaveChangesAsync();
        var r17 = await ReportFastTrackAsync(reporterAccount.Id, "Fast Track report by the first Reporter");
        var r18 = await ReportFastTrackAsync(otherAccount.Id, "Fast Track report by the second Reporter");
        var fastTrackResult = Guid.NewGuid();
        var fastTrackEntries = new List<CrewResultPhotoInput>();
        var clientId = Guid.NewGuid();
        for (var index = 0; index < 3; index++)
        {
            var captured = Guid.NewGuid();
            var jpeg = TestAfterJpeg(captured);
            var captureInput = seed.Fields.Capture with
            {
                OriginId = captured,
                CaptureOriginId = Guid.NewGuid(),
                ClientResultId = clientId,
                Purpose = "AFTER",
                CapturedAt = now,
                ChecksumSha256 = CrewPreparationTestClient.Hash(jpeg)
            };
            var entry = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, seed.Fields, captureInput,
                UploadSessionStatus.Verified, hasGps: false);
            fastTrackEntries.Add(entry);
            testPhotos.Add(entry.FileId, jpeg);
        }
        var resultJson = JsonSerializer.Serialize(new { after = fastTrackEntries }, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE dbo.CrewTaskRouteHolds WHERE TaskId={seed.Fields.Task};
            UPDATE dbo.CrewTasks SET RouteId={seed.Route},State='COMPLETED' WHERE Id={seed.Fields.Task};
            INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,
                DefectId,PointId,Kind,ResultJson,State,ReceivedAt,[Version])
            VALUES ({fastTrackResult},{seed.Project},{seed.Fields.Task},{seed.Fields.Capture.AssignmentId},1,{clientId},
                {new string('a', 64)},{fastTrackDefect.Id},{Guid.NewGuid()},'FAST_TRACK',{resultJson},'ACCEPTED',{now},2);
            INSERT dbo.CrewTaskResultReviews (ResultId,[Version],ActorId,Decision,ReviewedAt)
            VALUES ({fastTrackResult},2,{pmId},'ACCEPT',{now});
            """);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services => CrewPreparationTestClient.UseStorage(services, testPhotos));
        using var pm = await WebCookieTestClient.Login(factory, seed.PmEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, seed.SupervisorEmail);
        using var crew = await CrewCaptureAdmissionHttpTests.LoginAsync(factory, seed.Fields.CrewEmail);

        using var submission = await PostAsync(pm, seed.Path + "/submissions", Draft(seed, fastTrackResults: [fastTrackResult]));
        var plan = await ReadAsync(submission, HttpStatusCode.Created);
        var packageId = plan.GetProperty("packageId").GetGuid();
        var planRevisionId = plan.GetProperty("planRevisionId").GetGuid();
        var package = seed.Path + $"/{packageId}";
        using var decision = await PostAsync(supervisor, package + "/decision", new
        {
            planRevisionId,
            items = seed.Defects.Select(defectId => new { defectId, decision = "PASS" })
        }, Tag(submission));
        await ReadAsync(decision, HttpStatusCode.OK);
        using var dispatch = await PostAsync(pm, package + "/dispatch", new
        {
            planRevisionId,
            crewId = seed.Crew,
            expectedRevisionId = seed.Policy,
            endsAt = now.AddHours(1)
        }, Tag(decision));
        var offered = await ReadAsync(dispatch, HttpStatusCode.Created);
        var taskId = offered.GetProperty("taskId").GetGuid();
        var assignmentId = offered.GetProperty("assignmentId").GetGuid();
        var task = $"/api/v1/projects/{seed.Project}/crew-tasks/{taskId}";
        using var taskDetail = await crew.GetAsync(task);
        await ReadAsync(taskDetail, HttpStatusCode.OK);
        var cards = await crew.GetFromJsonAsync<JsonElement>("/api/v1/me/crew-tasks");
        var normalCard = cards.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("assignmentId").GetGuid() == assignmentId);
        Assert.Equal(2, normalCard.GetProperty("defectCount").GetInt32());
        Assert.Equal(0, normalCard.GetProperty("verificationTargetCount").GetInt32());
        var bundlePath = task + $"/bundle?assignmentId={assignmentId}";
        using var unopened = await crew.GetAsync(bundlePath);
        Assert.Equal(HttpStatusCode.Conflict, unopened.StatusCode);
        using var accept = await PostAsync(crew, task + "/accept",
            (await CrewPreparationTestClient.Download(crew, task, assignmentId, seed.Fields.Capture.DeviceId)).Request, Tag(taskDetail));
        await ReadAsync(accept, HttpStatusCode.OK);
        using var download = await crew.GetAsync(bundlePath);
        var bundle = await ReadAsync(download, HttpStatusCode.OK);
        Assert.Equal(seed.Defects.Order(), bundle.GetProperty("approvedItems").EnumerateArray()
            .Select(item => item.GetProperty("defectId").GetGuid()).Order());
        var round = bundle.GetProperty("round").GetInt32();
        var capture = seed.Fields.Capture with
        {
            AssignmentId = assignmentId,
            DeviceId = bundle.GetProperty("deviceId").GetGuid(),
            SnapshotId = bundle.GetProperty("snapshotId").GetGuid(),
            RevisionId = bundle.GetProperty("policy").GetProperty("revisionId").GetGuid(),
            TimeAnchorId = bundle.GetProperty("timeAnchorId").GetGuid()
        };
        var fields = seed.Fields with { Task = taskId, Capture = capture };
        var beforeAt = DateTimeOffset.UtcNow;
        var results = new List<Guid>();
        foreach (var defectId in seed.Defects)
        {
            var clientResultId = Guid.NewGuid();
            var before = await PhotosAsync(clientResultId, "BEFORE", beforeAt);
            var after = await PhotosAsync(clientResultId, "AFTER", DateTimeOffset.UtcNow);
            using var response = await PostAsync(crew, task + "/result-batches", new
            {
                capture.AssignmentId,
                capture.DeviceId,
                capture.SnapshotId,
                capture.RevisionId,
                capture.TimeAnchorId,
                batchId = Guid.NewGuid(),
                entries = new[] { new { clientResultId, kind = "NORMAL", defectId, round, before, after,
                    performedAt = beforeAt, finishedAt = after[^1].CapturedAt } }
            });
            var receipt = Assert.Single((await ReadAsync(response, HttpStatusCode.OK)).GetProperty("receipts").EnumerateArray());
            Assert.True(receipt.GetProperty("status").GetString() == "ACCEPTED", receipt.GetRawText());
            results.Add(receipt.GetProperty("resultId").GetGuid());
        }

        using var waiting = await pm.GetAsync(package + "/execution");
        Assert.False((await ReadAsync(waiting, HttpStatusCode.OK)).GetProperty("normalReviewReady").GetBoolean());
        using var progress = await crew.GetAsync(task + $"/progress?assignmentId={assignmentId}");
        var current = await ReadAsync(progress, HttpStatusCode.OK);
        Assert.Equal(results.Order(), current.GetProperty("requiredResultIds").EnumerateArray()
            .Select(value => value.GetGuid()).Order());
        using var incomplete = await PostAsync(crew, task + "/submit-normal",
            new { assignmentId, round, resultIds = results.Take(1), finishedAt = DateTimeOffset.UtcNow }, Tag(progress));
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        using var send = await PostAsync(crew, task + "/submit-normal",
            new { assignmentId, round, resultIds = results, finishedAt = DateTimeOffset.UtcNow }, Tag(progress));
        var sent = await ReadAsync(send, HttpStatusCode.OK);
        Assert.True(sent.GetProperty("normalReviewReady").GetBoolean());
        Assert.False(sent.GetProperty("routeReleased").GetBoolean());

        using var execution = await pm.GetAsync(package + "/execution");
        var rows = (await ReadAsync(execution, HttpStatusCode.OK)).GetProperty("rows").EnumerateArray().ToArray();
        Assert.Equal(2, rows.Length);
        foreach (var row in rows)
        {
            using var review = await PostAsync(pm, package + $"/attempts/{row.GetProperty("attemptId").GetGuid()}/review",
                new { decision = "ACCEPT" }, $"\"{row.GetProperty("version").GetString()}\"");
            await ReadAsync(review, HttpStatusCode.OK);
        }

        await PublishAsync(HttpStatusCode.Conflict);
        using var reporter = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(reporter, reporterAccount.UserName!);
        using var other = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(other, otherAccount.UserName!);
        Assert.Empty(await CheckReporterAsync(reporter, r17, "ACCEPTED"));
        Assert.Empty(await CheckReporterAsync(other, r18, "ACCEPTED"));
        Assert.Empty(await CheckReporterAsync(reporter, report.Id, "ACCEPTED"));
        using var ready = await supervisor.GetAsync(package + "/execution");
        Assert.True((await ReadAsync(ready, HttpStatusCode.OK)).GetProperty("canConfirm").GetBoolean());
        using var close = await PostAsync(supervisor, package + "/final-confirmation", new { planRevisionId, round }, Tag(ready));
        var closed = await ReadAsync(close, HttpStatusCode.OK);
        Assert.Equal("CLOSED", closed.GetProperty("state").GetString());
        Assert.True(closed.GetProperty("routeReleased").GetBoolean());
        Assert.False(await db.Database.SqlQuery<Guid>($"""
            SELECT TaskId AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId={seed.Project} AND RouteId={seed.Route}
            """).AnyAsync());

        var repairedNormal = await CheckReporterAsync(reporter, report.Id, "REPAIRED");
        var repairedFirst = await CheckReporterAsync(reporter, r17, "REPAIRED");
        var repairedOther = await CheckReporterAsync(other, r18, "REPAIRED");
        Assert.All(new[] { repairedNormal, repairedFirst, repairedOther }, photos => Assert.Equal(3, photos.Length));
        Assert.Empty(repairedFirst.Intersect(repairedOther));
        var publicPhotoId = repairedNormal[0];
        var evidencePath = $"/api/v1/reports/{report.Id}/evidence";
        var photoPath = evidencePath + $"/{publicPhotoId}/download";
        using var downloadPhoto = await reporter.GetAsync(photoPath);
        Assert.True(downloadPhoto.IsSuccessStatusCode, await downloadPhoto.Content.ReadAsStringAsync());
        Assert.Equal("image/jpeg", downloadPhoto.Content.Headers.ContentType?.MediaType);
        Assert.True(downloadPhoto.Headers.CacheControl is { Private: true, NoStore: true });
        var publicJpeg = await downloadPhoto.Content.ReadAsByteArrayAsync();
        Assert.True(publicJpeg.Length > 4 && publicJpeg.AsSpan(0, 2).SequenceEqual(new byte[] { 255, 216 }));
        Assert.DoesNotContain("private test metadata", System.Text.Encoding.ASCII.GetString(publicJpeg));
        using var wrongOwner = await other.GetAsync(photoPath);
        Assert.Equal(HttpStatusCode.NotFound, wrongOwner.StatusCode);
        using var wrongReport = await reporter.GetAsync(evidencePath + $"/{repairedFirst[0]}/download");
        Assert.Equal(HttpStatusCode.NotFound, wrongReport.StatusCode);
        using var fastTrackImage = await other.GetAsync($"/api/v1/reports/{r18}/evidence/{repairedOther[0]}/download");
        Assert.Equal(HttpStatusCode.OK, fastTrackImage.StatusCode);
        using var rawPhoto = await reporter.GetAsync(evidencePath + $"/{testPhotos.Keys.First()}/download");
        Assert.Equal(HttpStatusCode.NotFound, rawPhoto.StatusCode);
        await PublishAsync(HttpStatusCode.Conflict);
        var notice = Assert.Single(await db.Notifications.Where(item => item.SourceEntityId == report.Id).ToArrayAsync());
        Assert.Equal(reporterAccount.Id, notice.RecipientUserId);
        var notices = await db.Notifications.Where(item => item.SourceEntityId == r17 || item.SourceEntityId == r18).ToArrayAsync();
        Assert.Equal(reporterAccount.Id, Assert.Single(notices, item => item.SourceEntityId == r17).RecipientUserId);
        Assert.Equal(otherAccount.Id, Assert.Single(notices, item => item.SourceEntityId == r18).RecipientUserId);

        var recurrence = Defect.Create(Guid.NewGuid(), seed.Project, seed.Sections[0].VersionId, null, "POTHOLE",
            null, DefectSeverity.Low, DefectStatus.Verified, seed.Rows[0].Geometry!.Copy(), DateTimeOffset.UtcNow);
        db.Defects.Add(recurrence);
        await db.SaveChangesAsync();
        using var recurrenceLink = await PostAsync(pm, package + "/recurrences",
            new { previousDefectId = firstDefect, newDefectId = recurrence.Id, reason = "New damage after acceptance" }, Tag(close));
        var linked = await ReadAsync(recurrenceLink, HttpStatusCode.OK);
        Assert.Equal(packageId, linked.GetProperty("packageId").GetGuid());
        Assert.Equal(rows.Single(row => row.GetProperty("defectId").GetGuid() == firstDefect).GetProperty("attemptId").GetGuid(),
            linked.GetProperty("priorAttemptId").GetGuid());

        async Task<Guid> ReportFastTrackAsync(Guid owner, string title)
        {
            var id = Guid.NewGuid();
            var file = StoredFile.Create(Guid.NewGuid(), $"uploads/{id:N}", "report.jpg", "image/jpeg", 16,
                CrewPreparationTestClient.Hash(id.ToByteArray()), owner, now, null);
            var input = Report.Create(id, owner, title, now,
                [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, "fixture-version", owner)]);
            var newCase = IncidentCase.CreateUnassigned(Guid.NewGuid(), id, now);
            newCase.Triage(seed.Project, CaseVerificationMethod.ExistingEvidence, "Test Fast Track routing", now);
            db.AddRange(file, input, newCase, new HuyCaseReportLink
            {
                Id = Guid.NewGuid(),
                CaseId = newCase.Id,
                ReportId = id,
                StartedAt = now
            });
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.IncidentCases SET ActiveReportIdsJson={JsonSerializer.Serialize(new[] { id })}, Revision=Revision+1
                WHERE Id={newCase.Id}
                """);
            var version = await db.Defects.Where(row => row.Id == fastTrackDefect.Id)
                .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync();
            var facts = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, id,
                "fixture-fast-track"), seed.Project, "fixture-geometry");
            await new CandidateDecisionRepository(db).SaveAcceptedAsync(pmId, facts, CandidateDecisionKind.LinkExisting,
                null, fastTrackDefect.Id, Convert.ToBase64String(version), null, title, null, default);
            return id;
        }

        static async Task<Guid[]> CheckReporterAsync(HttpClient client, Guid id, string expectedStatus)
        {
            using var response = await client.GetAsync($"/api/v1/me/reports/{id}/progress");
            var progress = await ReadAsync(response, HttpStatusCode.OK);
            Assert.Equal(expectedStatus, progress.GetProperty("publicStatus").GetString());
            Assert.Equal(expectedStatus == "REPAIRED", progress.GetProperty("complete").GetBoolean());
            return progress.GetProperty("afterPhotoIds").EnumerateArray().Select(photo => photo.GetGuid()).ToArray();
        }

        async Task<CrewResultPhotoInput[]> PhotosAsync(Guid clientResultId, string purpose, DateTimeOffset capturedAt)
        {
            var photos = new CrewResultPhotoInput[3];
            for (var index = 0; index < photos.Length; index++)
            {
                var origin = Guid.NewGuid();
                var afterJpeg = TestAfterJpeg(origin);
                photos[index] = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, fields, capture with
                {
                    OriginId = origin,
                    CaptureOriginId = Guid.NewGuid(),
                    ClientResultId = clientResultId,
                    Purpose = purpose,
                    CapturedAt = capturedAt,
                    ChecksumSha256 = purpose == "AFTER"
                        ? CrewPreparationTestClient.Hash(afterJpeg) : origin.ToString("N") + origin.ToString("N")
                }, UploadSessionStatus.Verified, round: round);
                if (purpose == "AFTER") testPhotos.Add(photos[index].FileId, afterJpeg);
            }
            return photos;
        }

        async Task PublishAsync(HttpStatusCode status)
        {
            var casePath = $"/api/v1/cases/{incident.Id}";
            using var detail = await pm.GetAsync(casePath);
            await ReadAsync(detail, HttpStatusCode.OK);
            using var publication = await PostAsync(pm, casePath + "/publications", new
            {
                reportIds = new[] { report.Id },
                defectIds = new[] { firstDefect },
                evidenceIds = Array.Empty<Guid>(),
                summary = "Verified NORMAL completion",
                repairProgressStatus = "ACCEPTED"
            }, Tag(detail));
            await ReadAsync(publication, status);
        }
    }

    private static async Task SeedPolicyHeadAsync(RoadGuardDbContext db, PlanSeed seed)
    {
        var policy = seed.Policy;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ProjectFastTrackPolicyHeads (ProjectId, RevisionId) VALUES ({seed.Project}, {policy})
            """);
        foreach (var code in FixedDefectCatalog.Codes)
        {
            var rule = new ProjectFastTrackPolicyRule(code, code == "REPAIR_PATCH" ? "OBSERVE" : "NORMAL_ONLY");
            var definition = JsonSerializer.Serialize(rule, Json);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.ProjectFastTrackPolicyRules (RevisionId, Code, Definition) VALUES ({policy}, {code}, {definition})
                """);
        }
    }

    private async Task<PlanSeed> SeedAsync(RoadGuardSystem.Repositories.RoadGuardDbContext db)
    {
        var fixture = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync())
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        var supervisor = await sql.CreateUserAsync($"b5-supervisor-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await FixedDefectCatalogFixture.SeedAsync(db);
        var route = Guid.NewGuid();
        const int srid = 32648;
        var geometry = new GeometryFactory(new PrecisionModel(), srid);
        var sections = new (Guid Id, Guid VersionId)[2];
        var rows = new Defect[sections.Length];
        for (var index = 0; index < sections.Length; index++)
        {
            var longitude = 106.700 + index * 0.001;
            var start = Wgs84MetricProjection.Project(longitude, 10.77, srid)!;
            var finish = Wgs84MetricProjection.Project(longitude + 0.001, 10.77, srid)!;
            var anchor = Wgs84MetricProjection.Project(longitude + 0.0005, 10.77, srid)!;
            var road = RoadSection.Create(Guid.NewGuid(), fixture.Project, Guid.NewGuid().ToString("N"));
            var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
                geometry.CreateLineString([start, finish]), DateTimeOffset.UtcNow, "Route test");
            sections[index] = (road.Id, version.Id);
            rows[index] = Defect.Create(Guid.NewGuid(), fixture.Project, version.Id, null, "POTHOLE",
                null, DefectSeverity.Low, DefectStatus.Verified, geometry.CreatePoint(anchor), DateTimeOffset.UtcNow);
            db.AddRange(road, version, rows[index]);
        }
        await db.SaveChangesAsync();
        await CrewTaskRouteTestData.SeedRoute(db, fixture.Project, route, "b5-test-route", sections);
        return new(fixture.Project, route, rows, sections, fixture.ManagerEmail, supervisor.Email!, fixture.Crew,
            fixture.Capture.RevisionId, fixture);
    }

    private static object Draft(PlanSeed seed, Guid? previousRevisionId = null, Guid[]? defects = null, Guid[]? fastTrackResults = null) => new
    {
        routeId = seed.Route,
        previousRevisionId,
        fastTrackResultIds = fastTrackResults ?? [],
        items = (defects ?? seed.Defects).Select(defectId => new { defectId, method = "Repair with compatible mix", feasible = true, checkIds = new[] { "surface-clean" } })
    };

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object payload, string? tag = null, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (tag is not null) request.Headers.IfMatch.ParseAdd(tag);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        Assert.True(expected == response.StatusCode, $"Expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal(code, (await ReadAsync(response, status)).GetProperty("code").GetString());

    private static string Tag(HttpResponseMessage response) => response.Headers.ETag?.ToString() ?? throw new InvalidOperationException("Missing ETag");

    private sealed record PlanSeed(Guid Project, Guid Route, Defect[] Rows, (Guid Id, Guid VersionId)[] Sections,
        string PmEmail, string SupervisorEmail, Guid Crew, Guid Policy, CrewCaptureAdmissionHttpTests.Seed Fields)
    {
        internal Guid[] Defects => Rows.Select(row => row.Id).ToArray();
        internal string Path => $"/api/v1/projects/{Project}/repair-packages";
    }
}
