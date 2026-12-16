using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Offline;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Spatial;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class B5NormalExecutionHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task WaitsForWholeRoundAndClosesOnlyCurrentHoldsAfterMixedReworkAndVerification()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        await FixedDefectCatalogFixture.SeedAsync(db);
        var supervisorAccount = await fixture.CreateUserAsync("b5-sup-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
        var pmId = await db.Users.Where(user => user.Email == seed.ManagerEmail).Select(user => user.Id).SingleAsync();
        var route = await db.Database.SqlQuery<Guid>($"SELECT RouteId AS [Value] FROM dbo.CrewTasks WHERE Id={seed.Task}").SingleAsync();
        var section = (await CrewTaskRouteTestData.SeedSections(db, seed.Project))[0];
        await CrewTaskRouteTestData.InsertSection(db, seed.Project, route, 0, section);
        var defectIds = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        var now = DateTimeOffset.UtcNow;
        foreach (var defect in defectIds)
            db.Defects.Add(Defect.Create(defect, seed.Project, section.VersionId, null, "POTHOLE",
                null, DefectSeverity.Low, DefectStatus.Verified, new Point(Wgs84MetricProjection.Project(106.701, 10.77, 32648)!) { SRID = 32648 }, now.AddDays(-1)));
        await db.SaveChangesAsync();
        var linked = Guid.NewGuid();
        var unrelated = Guid.NewGuid();
        db.AddRange(
            RepairObligation.Create(linked, seed.Project, defectIds[2], RepairObligationKind.FormalRepair, true,
                RepairActualScope.Create(Guid.NewGuid(), section.Id, "v1", "Repair", 0, 1, 0, 1)),
            RepairObligation.Create(unrelated, seed.Project, defectIds[2], RepairObligationKind.FormalRepair, true,
                RepairActualScope.Create(Guid.NewGuid(), section.Id, "v1", "Independent", 2, 3, 0, 1)));
        await db.SaveChangesAsync();

        var package = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var due = now.AddMinutes(-5);
        var scope = JsonSerializer.Serialize(new
        {
            defects = defectIds.Select(id => new CrewTaskDefect(id, "POTHOLE", new(10.77, 106.701, 6), [], "LOW")),
            targets = Array.Empty<CrewTaskTarget>(),
            evidence = Array.Empty<CrewTaskEvidence>()
        }, WebJson);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,TaskId,State,CreatedAt)
            VALUES ({package},{seed.Project},{route},{seed.Task},'DISPATCHED',{now.AddHours(-4)});
            INSERT dbo.NormalRepairPlanRevisions (Id,PackageId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
            VALUES ({revision},{package},'APPROVED','v1','[]',{pmId},{now.AddHours(-4)});
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={revision} WHERE Id={package};
            UPDATE dbo.CrewTasks SET Kind='NORMAL', PackageId={package}, EndsAt={due}, WorkScope={scope} WHERE Id={seed.Task};
            INSERT dbo.NormalRepairRounds (TaskId,[Round],DueAt) VALUES ({seed.Task},1,{due});
            """);
        var attempts = defectIds.Select(_ => Guid.NewGuid()).ToArray();
        var originalResults = defectIds.Select(_ => Guid.NewGuid()).ToArray();
        var originalPoints = defectIds.Select(_ => Guid.NewGuid()).ToArray();
        var photos = Enumerable.Range(0, 6).Select(_ => new { fileId = Guid.NewGuid(), sourceId = Guid.NewGuid() }).ToArray();
        var evidence = JsonSerializer.Serialize(new { before = photos[..3], after = photos[3..], evidenceRefs = photos });
        for (var i = 0; i < defectIds.Length; i++)
        {
            var defect = defectIds[i];
            await ResultAsync(defect, originalResults[i], originalPoints[i], 1, "NORMAL");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({seed.Project},{defect},{package});
                INSERT dbo.NormalRepairPlanItems (PackageId,RevisionId,DefectId,RoadSectionVersionId,Method,CheckIds,Decision)
                VALUES ({package},{revision},{defect},{section.VersionId},'Patch','["CLEAN"]','PASS');
                INSERT dbo.NormalRepairRoundItems (TaskId,[Round],DefectId,AttemptId,Kind,ResultId)
                VALUES ({seed.Task},1,{defect},{attempts[i]},'NORMAL',{originalResults[i]});
                """);
        }
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairObligationLinks (ObligationId,PackageId,DefectId) VALUES ({linked},{package},{defectIds[2]})
            """);

        var r17 = await CreateReportAsync("R17", defectIds[0]);
        var r18 = await CreateReportAsync("R18", defectIds[1]);
        var r19 = await CreateReportAsync("R19", defectIds[0]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), r17.Report.Id, now);
        incident.Triage(seed.Project, CaseVerificationMethod.ExistingEvidence, "Confirm source for the fixture", now);
        db.Add(incident);
        foreach (var report in new[] { r17.Report, r18.Report, r19.Report })
            db.Set<HuyCaseReportLink>().Add(new() { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var reportIds = JsonSerializer.Serialize(new[] { r17.Report.Id, r18.Report.Id, r19.Report.Id });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.IncidentCases SET ActiveReportIdsJson={reportIds},Revision=Revision+1 WHERE Id={incident.Id}
            """);

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        using var supervisor = await WebCookieTestClient.Login(factory, supervisorAccount.Email!);
        var path = $"/api/v1/projects/{seed.Project}/repair-packages/{package}";
        using var received = await pm.GetAsync(path + "/execution");
        var waiting = await ReadAsync(received);
        Assert.Equal(3, waiting.GetProperty("submittedCount").GetInt32());
        Assert.False(waiting.GetProperty("normalReviewReady").GetBoolean());
        Assert.False(Row(waiting, defectIds[0]).GetProperty("canReview").GetBoolean());
        Assert.Empty(Row(waiting, defectIds[0]).GetProperty("beforeFileIds").EnumerateArray());
        Assert.Empty(waiting.GetProperty("evidenceRefs").EnumerateArray());
        using var early = await ReviewAsync(pm, attempts[0], Tag(Row(waiting, defectIds[0])), "ACCEPT");
        await AssertProblemAsync(early, HttpStatusCode.Conflict, "package_incomplete");

        await MarkSubmittedAsync(1);
        using var readyResponse = await pm.GetAsync(path + "/execution");
        var ready = await ReadAsync(readyResponse);
        Assert.True(ready.GetProperty("normalReviewReady").GetBoolean());
        Assert.True(Row(ready, defectIds[0]).GetProperty("canReview").GetBoolean());
        Assert.Equal(3, Row(ready, defectIds[0]).GetProperty("beforeFileIds").GetArrayLength());
        using var forbiddenReview = await ReviewAsync(supervisor, attempts[0], Tag(Row(ready, defectIds[0])), "ACCEPT");
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenReview.StatusCode);
        using var verify = await ReviewAsync(pm, attempts[2], Tag(Row(ready, defectIds[2])), "VERIFY_AGAIN", "Photos blurred");
        Assert.Equal(originalResults[2], (await ReadAsync(verify)).GetProperty("sourceResultId").GetGuid());
        using var rework = await ReviewAsync(pm, attempts[1], Tag(Row(ready, defectIds[1])), "REWORK", "Rework patch");
        await ReadAsync(rework);
        using var noDeadline = await ReviewAsync(pm, attempts[0], Tag(Row(ready, defectIds[0])), "ACCEPT");
        await AssertProblemAsync(noDeadline, HttpStatusCode.Conflict, "round_deadline_required");

        var newDue = now.AddHours(4);
        var racing = await Task.WhenAll(
            ReviewAsync(pm, attempts[0], Tag(Row(ready, defectIds[0])), "ACCEPT", nextEndsAt: newDue),
            ReviewAsync(pm, attempts[0], Tag(Row(ready, defectIds[0])), "ACCEPT", nextEndsAt: newDue));
        using var successful = Assert.Single(racing, response => response.StatusCode == HttpStatusCode.OK);
        using var stale = Assert.Single(racing, response => response.StatusCode == HttpStatusCode.PreconditionFailed);
        Assert.Equal(2, (await ReadAsync(successful)).GetProperty("nextRound").GetInt32());

        using var secondResponse = await pm.GetAsync(path + "/execution");
        var second = await ReadAsync(secondResponse);
        Assert.True(Row(second, defectIds[0]).GetProperty("inherited").GetBoolean());
        Assert.Equal(2, second.GetProperty("currentRoundRequiredCount").GetInt32());
        Assert.False(second.GetProperty("normalReviewReady").GetBoolean());
        Assert.Equal("NORMAL", Row(second, defectIds[1]).GetProperty("kind").GetString());
        Assert.Equal("VERIFICATION", Row(second, defectIds[2]).GetProperty("kind").GetString());
        Assert.Equal(originalPoints[2], Row(second, defectIds[2]).GetProperty("pointId").GetGuid());
        Assert.Equal(originalResults[2], Row(second, defectIds[2]).GetProperty("sourceResultId").GetGuid());

        var results = new[] { Guid.NewGuid(), Guid.NewGuid() };
        await ResultAsync(defectIds[1], results[0], Guid.NewGuid(), 2, "NORMAL");
        await ResultAsync(defectIds[2], results[1], originalPoints[2], 2, "VERIFICATION");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairRoundItems SET ResultId={results[0]} WHERE TaskId={seed.Task} AND [Round]=2 AND DefectId={defectIds[1]};
            UPDATE dbo.NormalRepairRoundItems SET ResultId={results[1]} WHERE TaskId={seed.Task} AND [Round]=2 AND DefectId={defectIds[2]};
            """);
        await MarkSubmittedAsync(2);
        using var round2 = await pm.GetAsync(path + "/execution");
        var current = await ReadAsync(round2);
        using var earlyClose = await PostAsync(supervisor, path + "/final-confirmation", new { planRevisionId = revision, round = 2 },
            round2.Headers.ETag!.Tag);
        await AssertProblemAsync(earlyClose, HttpStatusCode.Conflict, "package_incomplete");
        var decisions = await Task.WhenAll(defectIds.Skip(1).Select(defect =>
        {
            var row = Row(current, defect);
            return ReviewAsync(pm, row.GetProperty("attemptId").GetGuid(), Tag(row), "ACCEPT");
        }));
        foreach (var decision in decisions)
        {
            using (decision) await ReadAsync(decision);
        }

        using var finalView = await supervisor.GetAsync(path + "/execution");
        var final = await ReadAsync(finalView);
        Assert.True(final.GetProperty("canConfirm").GetBoolean());
        Assert.Equal(3, final.GetProperty("acceptedCount").GetInt32());
        await PublishAsync(r17.Report.Id, defectIds[0], HttpStatusCode.Conflict);
        var confirmation = new { planRevisionId = revision, round = 2 };
        var finalTag = finalView.Headers.ETag!.Tag;
        var closeKey = Guid.NewGuid();
        var holdBefore = await RouteHolderAsync();
        Assert.Equal(seed.Task, holdBefore);
        var otherDefect = Guid.NewGuid();
        db.Defects.Add(Defect.Create(otherDefect, seed.Project, section.VersionId, null, "POTHOLE",
            null, DefectSeverity.Low, DefectStatus.Verified, new Point(Wgs84MetricProjection.Project(106.701, 10.77, 32648)!) { SRID = 32648 }, now.AddDays(-1)));
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM dbo.NormalRepairClaims WHERE PackageId={package} AND DefectId={defectIds[0]};
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({seed.Project},{otherDefect},{package});
            """);
        using var invalidClaimScope = await PostAsync(supervisor, path + "/final-confirmation", confirmation, finalTag, closeKey);
        await AssertProblemAsync(invalidClaimScope, HttpStatusCode.Conflict, "package_incomplete");
        Assert.Equal(seed.Task, await RouteHolderAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            DELETE FROM dbo.NormalRepairClaims WHERE PackageId={package} AND DefectId={otherDefect};
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({seed.Project},{defectIds[0]},{package});
            """);
        // Missing pin must roll the previously attempted hold and claim releases back.
        var releaseAt = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ProjectFastTrackPolicyPins SET ReleasedAt={releaseAt} WHERE TaskId={seed.Task}");
        using var rollback = await PostAsync(supervisor, path + "/final-confirmation", confirmation, finalTag, closeKey);
        await AssertProblemAsync(rollback, HttpStatusCode.Conflict, "package_incomplete");
        Assert.Equal(seed.Task, await RouteHolderAsync());
        Assert.Equal(3, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.NormalRepairClaims WHERE PackageId={package} AND ReleasedAt IS NULL
            """).SingleAsync());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.ProjectFastTrackPolicyPins SET ReleasedAt=NULL WHERE TaskId={seed.Task}");

        Assert.False(await db.Notifications.AnyAsync(notice => notice.SourceEntityId == r17.Report.Id ||
            notice.SourceEntityId == r18.Report.Id || notice.SourceEntityId == r19.Report.Id));

        var closeRace = await Task.WhenAll(
            PostAsync(supervisor, path + "/final-confirmation", confirmation, finalTag, closeKey),
            PostAsync(supervisor, path + "/final-confirmation", confirmation, finalTag, closeKey));
        using var closed = Assert.Single(closeRace, response => !response.Headers.Contains("Idempotency-Replayed"));
        using var concurrentReplay = Assert.Single(closeRace, response => response.Headers.Contains("Idempotency-Replayed"));
        var accepted = await ReadAsync(closed);
        Assert.Equal(accepted.GetRawText(), (await ReadAsync(concurrentReplay)).GetRawText());
        Assert.Equal("CLOSED", accepted.GetProperty("state").GetString());
        Assert.True(accepted.GetProperty("routeReleased").GetBoolean());
        Assert.Null(await RouteHolderAsync());

        var closedTag = closed.Headers.ETag!.Tag;
        using var blockedWithdrawal = await PostAsync(pm, path + "/withdraw",
            new { planRevisionId = revision, reason = "Too late" }, closedTag);
        await AssertProblemAsync(blockedWithdrawal, HttpStatusCode.Conflict, "plan_not_withdrawable");
        var newDefect = Guid.NewGuid();
        db.Defects.Add(Defect.Create(newDefect, seed.Project, section.VersionId, null, "POTHOLE", null,
            DefectSeverity.Low, DefectStatus.Verified,
            new Point(Wgs84MetricProjection.Project(106.701, 10.77, 32648)!) { SRID = 32648 }, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var recurrence = new { previousDefectId = defectIds[0], newDefectId = newDefect, reason = "New damage after closure" };
        var recurrenceKey = Guid.NewGuid();
        using var invalid = await PostAsync(pm, path + "/recurrences", recurrence with { newDefectId = otherDefect }, closedTag);
        await AssertProblemAsync(invalid, HttpStatusCode.Conflict, "genuine_recurrence_source_required");
        using var linkedAgain = await PostAsync(pm, path + "/recurrences", recurrence, closedTag, recurrenceKey);
        var link = await ReadAsync(linkedAgain);
        Assert.Equal(attempts[0], link.GetProperty("priorAttemptId").GetGuid());
        Assert.Equal(package, link.GetProperty("packageId").GetGuid());
        using var replayLink = await PostAsync(pm, path + "/recurrences", recurrence, closedTag, recurrenceKey);
        Assert.Equal(link.GetRawText(), (await ReadAsync(replayLink)).GetRawText());
        using var duplicateLink = await PostAsync(pm, path + "/recurrences", recurrence, closedTag);
        await AssertProblemAsync(duplicateLink, HttpStatusCode.Conflict, "recurrence_already_linked");
        using var worklist = await pm.GetAsync($"/api/v1/projects/{seed.Project}/defects/worklist?routeId={route}");
        var inventory = (await ReadAsync(worklist)).GetProperty("items").EnumerateArray().ToArray();
        Assert.Equal(defectIds[0], inventory.Single(x => x.GetProperty("defectId").GetGuid() == newDefect)
            .GetProperty("previousDefectId").GetGuid());
        Assert.Equal(package, inventory.Single(x => x.GetProperty("defectId").GetGuid() == defectIds[0])
            .GetProperty("acceptedPackageId").GetGuid());
        Assert.Null(await RouteHolderAsync());

        var submitPath = $"/api/v1/projects/{seed.Project}/repair-packages/submissions";
        object Plan(Guid defect) => new
        {
            routeId = route,
            items = new[] { new { defectId = defect, method = "Patch", feasible = true, checkIds = new[] { "CLEAN" } } },
            fastTrackResultIds = Array.Empty<Guid>()
        };
        using var duplicatePlan = await PostAsync(pm, submitPath, Plan(defectIds[0]), null);
        await AssertProblemAsync(duplicatePlan, HttpStatusCode.Conflict, "result_not_ready");
        using var freshPlan = await PostAsync(pm, submitPath, Plan(otherDefect), null);
        await ReadAsync(freshPlan, HttpStatusCode.Created);

        using var lifecycle = await supervisor.GetAsync($"/api/v1/projects/{seed.Project}/lifecycle");
        var outstanding = (await ReadAsync(lifecycle)).GetProperty("outstandingMandatoryObligationIds").EnumerateArray()
            .Select(value => value.GetGuid()).ToArray();
        Assert.DoesNotContain(linked, outstanding);
        Assert.Contains(unrelated, outstanding);

        await PublishAsync(r17.Report.Id, defectIds[1], HttpStatusCode.Conflict);
        await PublishAsync(r17.Report.Id, defectIds[0], HttpStatusCode.Conflict);
        await PublishAsync(r19.Report.Id, defectIds[0], HttpStatusCode.Conflict);
        await PublishAsync(r18.Report.Id, defectIds[1], HttpStatusCode.Conflict);
        await PublishAsync(r19.Report.Id, defectIds[0], HttpStatusCode.Conflict);
        foreach (var recipient in new[] { r17, r18, r19 })
        {
            var notice = Assert.Single(await db.Notifications.Where(n => n.SourceEntityId == recipient.Report.Id).ToArrayAsync());
            Assert.Equal(recipient.Report.ReporterUserId, notice.RecipientUserId);
            Assert.True(await db.OutboxMessages.AnyAsync(message => message.Id == notice.Id));
            using var reporter = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
            await H5OfflinePositiveHttpTests.LoginAsync(reporter, recipient.Username);
            using var ownProgress = await reporter.GetAsync($"/api/v1/me/reports/{recipient.Report.Id}/progress");
            var progress = await ReadAsync(ownProgress);
            Assert.Equal("REPAIRED", progress.GetProperty("publicStatus").GetString());
            Assert.True(progress.GetProperty("complete").GetBoolean());
            Assert.Equal(1, progress.GetProperty("completed").GetInt32());
            foreach (var defect in defectIds)
                Assert.DoesNotContain(defect.ToString(), progress.GetRawText(), StringComparison.OrdinalIgnoreCase);
            var otherReport = recipient.Report.Id == r17.Report.Id ? r18.Report.Id : r17.Report.Id;
            using var otherProgress = await reporter.GetAsync($"/api/v1/me/reports/{otherReport}/progress");
            Assert.Equal(HttpStatusCode.NotFound, otherProgress.StatusCode);
        }

        var laterTask = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTasks (Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope)
            SELECT {laterTask},ProjectId,RouteId,'SURVEY','DRAFT',EndsAt,{DateTimeOffset.UtcNow},CreatedBy,RouteSnapshot,WorkScope
            FROM dbo.CrewTasks WHERE Id={seed.Task};
            INSERT dbo.CrewTaskRouteHolds (ProjectId,RouteId,TaskId) VALUES ({seed.Project},{route},{laterTask});
            """);
        using var replay = await PostAsync(supervisor, path + "/final-confirmation", confirmation, finalTag, closeKey);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(accepted.GetRawText(), (await ReadAsync(replay)).GetRawText());
        Assert.Equal(laterTask, await RouteHolderAsync());

        async Task<(Report Report, string Username)> CreateReportAsync(string label, Guid defect)
        {
            var owner = await fixture.CreateUserAsync($"b5-{label}-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
            var file = StoredFile.Create(Guid.NewGuid(), $"fixture/{label}/{Guid.NewGuid():N}", "report.jpg",
                "image/jpeg", 4, new string('b', 64), owner.Id, now, null);
            var report = Report.Create(Guid.NewGuid(), owner.Id, label, now,
                [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, "fixture-version", owner.Id)]);
            db.AddRange(file, FileScope.CreatePrivate(Guid.NewGuid(), file.Id, owner.Id, now), report);
            await db.SaveChangesAsync();
            var version = await db.Defects.Where(row => row.Id == defect)
                .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync();
            var source = CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id,
                "fixture-source"), seed.Project, "fixture-geometry");
            await new CandidateDecisionRepository(db).SaveAcceptedAsync(pmId, source, CandidateDecisionKind.LinkExisting,
                null, defect, Convert.ToBase64String(version), null, "Current Reporter source for the defect", null, default);
            return (report, owner.UserName!);
        }

        async Task PublishAsync(Guid report, Guid defect, HttpStatusCode expected)
        {
            var casePath = $"/api/v1/cases/{incident.Id}";
            using var current = await pm.GetAsync(casePath);
            var tag = current.Headers.ETag?.Tag;
            Assert.True(tag is not null, await current.Content.ReadAsStringAsync());
            using var publication = await PostAsync(pm, casePath + "/publications", new
            {
                reportIds = new[] { report },
                defectIds = new[] { defect },
                evidenceIds = Array.Empty<Guid>(),
                summary = "Verified NORMAL completion",
                repairProgressStatus = "ACCEPTED"
            }, tag);
            await ReadAsync(publication, expected);
        }

        Task<Guid?> RouteHolderAsync() => db.Database.SqlQuery<Guid?>($"""
            SELECT TaskId AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId={seed.Project} AND RouteId={route}
            """).SingleOrDefaultAsync();

        Task MarkSubmittedAsync(int round) => db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairRounds SET SubmittedAt={DateTimeOffset.UtcNow} WHERE TaskId={seed.Task} AND [Round]={round};
            UPDATE dbo.CrewTasks SET State='SUBMITTED' WHERE Id={seed.Task};
            """);

        Task ResultAsync(Guid defect, Guid result, Guid point, int round, string kind) =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,[Round],ClientResultId,PayloadHash,DefectId,
                    VerificationTargetId,PointId,Kind,ResultJson,State,ReceivedAt)
                VALUES ({result},{seed.Project},{seed.Task},{seed.Capture.AssignmentId},{round},{Guid.NewGuid()},{new string('a', 64)},
                    {defect},{(kind == "VERIFICATION" ? (Guid?)point : null)},{point},{kind},
                    {evidence},'PENDING_PM',{DateTimeOffset.UtcNow});
                """);

        Task<HttpResponseMessage> ReviewAsync(HttpClient client, Guid attempt, string tag, string decision,
            string? reason = null, DateTimeOffset? nextEndsAt = null) =>
            PostAsync(client, path + $"/attempts/{attempt}/review", new { decision, reason, nextEndsAt }, tag);
    }

    private static string Tag(JsonElement row) => $"\"{row.GetProperty("version").GetString()}\"";

    private static JsonElement Row(JsonElement execution, Guid defect) => Assert.Single(execution.GetProperty("rows").EnumerateArray(),
        row => row.GetProperty("defectId").GetGuid() == defect);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object payload, string? tag, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (tag is not null) request.Headers.IfMatch.ParseAdd(tag);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadAsync(HttpResponseMessage response, HttpStatusCode expected = HttpStatusCode.OK)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == expected, $"Expected {expected}, got {response.StatusCode}: {body}");
        using var doc = JsonDocument.Parse(body);
        return doc.RootElement.Clone();
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal(code, (await ReadAsync(response, status)).GetProperty("code").GetString());
}
