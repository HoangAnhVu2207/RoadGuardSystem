using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.TestFixtures;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class CrewTaskAssignmentHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly DateOnly Since = new(2000, 1, 1);

    [Fact]
    public async Task W17FiltersByMemberUserBeforePagingAndRechecksProjectAccess()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await Seed(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var revision = await PublishPolicy(pm, seed.ProjectId);
        var roster = await pm.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seed.ProjectId}/members?role=CREW");
        var member = Assert.Single(roster.GetProperty("items").EnumerateArray(), m => m.GetProperty("userId").GetGuid() == seed.CrewA.Id);
        var crewId = member.GetProperty("userId").GetGuid();
        var other = seed.CrewB.Id;
        var route = seed.RouteId;
        // In SQL Server's uniqueidentifier order, B precedes A and the other route splits A's two tasks.
        var holder = Guid.Parse("00000000-0000-0000-0000-000000000001");
        var first = Guid.Parse("00000000-0000-0000-0000-000000000002");
        var last = Guid.Parse("00000000-0000-0000-0000-000000000004");
        foreach (var (id, userId, routeId) in new[]
        {
            (holder, other, route),
            (first, crewId, route),
            (Guid.Parse("00000000-0000-0000-0000-000000000003"), crewId, seed.OtherRouteId),
            (last, crewId, route)
        })
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.CrewTasks(Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                    AssignmentId,CrewId,RevisionId,AssignedAt)
                VALUES({id},{seed.ProjectId},{routeId},'SURVEY','OFFERED',DATEADD(day,1,SYSDATETIMEOFFSET()),SYSDATETIMEOFFSET(),
                    {seed.Manager.Id},'[]','[]',NEWID(),{userId},{revision},SYSDATETIMEOFFSET())
                """);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskRouteHolds(ProjectId,RouteId,TaskId) VALUES({seed.ProjectId},{route},{holder})
            """);
        var all = $"{seed.Tasks}?routeId={route}&limit=1";
        var filtered = $"{all}&crewId={crewId}";
        var page = await pm.GetFromJsonAsync<JsonElement>(filtered);
        var row = Assert.Single(page.GetProperty("items").EnumerateArray());
        Assert.Equal(first, row.GetProperty("taskId").GetGuid());
        Assert.Equal(crewId, row.GetProperty("crewId").GetGuid());
        Assert.Equal(holder, page.GetProperty("heldByTaskId").GetGuid());
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}$", page.GetProperty("heldByTaskCode").GetString()!);
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        var next = await pm.GetFromJsonAsync<JsonElement>($"{filtered}&cursor={cursor}");
        Assert.Equal(last, Assert.Single(next.GetProperty("items").EnumerateArray()).GetProperty("taskId").GetGuid());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        var lastCode = next.GetProperty("items")[0].GetProperty("taskCode").GetString()!;
        var byCode = await pm.GetFromJsonAsync<JsonElement>($"{all}&search=%20{lastCode.ToLowerInvariant()}%20");
        Assert.Equal(last, Assert.Single(byCode.GetProperty("items").EnumerateArray()).GetProperty("taskId").GetGuid());
        foreach (var wrongId in new[] { member.GetProperty("membershipId").GetGuid(), row.GetProperty("assignmentId").GetGuid() })
            Assert.Empty((await pm.GetFromJsonAsync<JsonElement>($"{all}&crewId={wrongId}")).GetProperty("items").EnumerateArray());

        var legacy = await pm.GetFromJsonAsync<JsonElement>(all);
        Assert.Equal(other, legacy.GetProperty("items")[0].GetProperty("crewId").GetGuid());
        var legacyCursor = legacy.GetProperty("nextCursor").GetGuid();
        var second = await pm.GetFromJsonAsync<JsonElement>($"{all}&cursor={legacyCursor}");
        Assert.Equal(first, second.GetProperty("items")[0].GetProperty("taskId").GetGuid());
        foreach (var invalid in new[]
        {
            $"{all}&crewId={other}&cursor={cursor}", $"{all}&cursor={cursor}", $"{filtered}&cursor={legacyCursor}",
            $"{seed.Tasks}?routeId={seed.OtherRouteId}&limit=1&crewId={crewId}&cursor={cursor}",
            $"{seed.Tasks}?routeId={route}&limit=2&crewId={crewId}&cursor={cursor}",
            $"{all}&crewId={Guid.Empty}", $"{filtered}&cursor=invalid", $"{all}&crewId=", $"{filtered}&crewId={other}"
        })
            await AssertProblem(await pm.GetAsync(invalid), HttpStatusCode.BadRequest, "validation_error");

        var manager = await User(UserRoleCode.ProjectManager);
        using var otherPm = await WebCookieTestClient.Login(factory, manager.Email!);
        await AssertProblem(await otherPm.GetAsync(filtered), HttpStatusCode.Forbidden, "access_forbidden");
        db.Add(Membership(seed.ProjectId, manager));
        await db.SaveChangesAsync();
        await AssertProblem(await otherPm.GetAsync($"{filtered}&cursor={cursor}"), HttpStatusCode.BadRequest, "validation_error");
        var ownPage = await otherPm.GetFromJsonAsync<JsonElement>(filtered);
        var ownCursor = Uri.EscapeDataString(ownPage.GetProperty("nextCursor").GetString()!);
        await db.ProjectMembers.Where(m => m.ProjectId == seed.ProjectId && m.UserId == manager.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        await AssertProblem(await otherPm.GetAsync($"{filtered}&cursor={ownCursor}"), HttpStatusCode.Forbidden, "access_forbidden");
    }

    [Fact]
    public async Task CrewTaskEntryPointsRequireAuthentication()
    {
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/api/v1/me/crew-tasks");
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

        using var create = await client.PostAsJsonAsync($"/api/v1/projects/{Guid.NewGuid()}/crew-tasks",
            new
            {
                kind = "SURVEY",
                routeId = Guid.NewGuid(),
                defectIds = Array.Empty<Guid>(),
                verificationTargets = Array.Empty<object>(),
                endsAt = DateTimeOffset.UtcNow.AddDays(1)
            });
        Assert.Equal(HttpStatusCode.Unauthorized, create.StatusCode);
    }

    [Fact]
    public async Task SurveyOfferPinsPolicyAndRouteUntilCrewCompletesWithoutFindings()
    {
        await using var db = fixture.CreateDbContext();
        var seeded = await Seed(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seeded.Manager.Email!);
        using var crew = await AndroidLogin(factory, seeded.CrewA);
        using var otherCrew = await AndroidLogin(factory, seeded.CrewB);
        var deviceId = await RegisterDevice(crew, seeded.ProjectId, seeded.CrewA.Id);

        var deadline = DateTimeOffset.UtcNow.AddHours(4);
        var input = new CrewTaskDraftInput("SURVEY", seeded.RouteId, [], [], deadline);
        using var noPolicy = await Post(pm, seeded.Tasks, input);
        await AssertProblem(noPolicy, HttpStatusCode.Conflict, "policy_incomplete");
        var revisionId = await PublishPolicy(pm, seeded.ProjectId);
        using var missingRoute = await Post(pm, seeded.Tasks, input with { RouteId = seeded.SectionIds[0] });
        await AssertProblem(missingRoute, HttpStatusCode.UnprocessableEntity, "invalid_scope");

        var draft = await Draft(pm, seeded.Tasks, input);
        Assert.Equal(0, await CountHolds(db, seeded.ProjectId));
        var task = seeded.Tasks + "/" + draft.Id;
        Assert.False((await pm.GetFromJsonAsync<JsonElement>(task)).TryGetProperty("verificationTargets", out _));
        using var stale = await Post(pm, task + "/assign", new CrewTaskAssignInput(seeded.CrewA.Id, Guid.NewGuid()), draft.Tag);
        await AssertProblem(stale, HttpStatusCode.Conflict, "stale_policy");
        Assert.Equal(0, await CountHolds(db, seeded.ProjectId));

        using var offered = await Post(pm, task + "/assign", new CrewTaskAssignInput(seeded.CrewA.Id, revisionId), draft.Tag);
        var offer = await Body(offered, HttpStatusCode.OK);
        Assert.Equal(revisionId, offer.GetProperty("revisionId").GetGuid());
        var assignmentId = offer.GetProperty("assignmentId").GetGuid();
        var taskCode = offer.GetProperty("taskCode").GetString()!;
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}$", taskCode);
        var pmDetail = await pm.GetFromJsonAsync<JsonElement>(task);
        Assert.Equal(taskCode, pmDetail.GetProperty("taskCode").GetString());
        Assert.Equal(taskCode, pmDetail.GetProperty("heldByTaskCode").GetString());
        Assert.Equal(draft.Id, await Holder(db, seeded.ProjectId, seeded.RouteId));
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.ProjectFastTrackPolicyPins
            WHERE ProjectId = {seeded.ProjectId} AND TaskId = {draft.Id} AND RevisionId = {revisionId} AND ReleasedAt IS NULL
            """).SingleAsync());

        var inbox = await crew.GetFromJsonAsync<JsonElement>("/api/v1/me/crew-tasks");
        var entry = Assert.Single(inbox.GetProperty("items").EnumerateArray());
        Assert.Equal(draft.Id, entry.GetProperty("taskId").GetGuid());
        Assert.Equal(taskCode, entry.GetProperty("taskCode").GetString());
        Assert.Equal(JsonValueKind.Null, entry.GetProperty("defectCount").ValueKind);
        Assert.Equal(seeded.ProjectId, entry.GetProperty("projectId").GetGuid());
        Assert.Equal(assignmentId, entry.GetProperty("assignmentId").GetGuid());
        Assert.Equal(JsonValueKind.Null, inbox.GetProperty("nextCursor").ValueKind);
        var otherInbox = await otherCrew.GetFromJsonAsync<JsonElement>("/api/v1/me/crew-tasks");
        Assert.Empty(otherInbox.GetProperty("items").EnumerateArray());

        var mobileSearch = $"/api/v1/me/crew-tasks?search={taskCode.ToLowerInvariant()}";
        Assert.Single((await crew.GetFromJsonAsync<JsonElement>(mobileSearch)).GetProperty("items").EnumerateArray());
        Assert.Empty((await otherCrew.GetFromJsonAsync<JsonElement>(mobileSearch)).GetProperty("items").EnumerateArray());
        var beforeAccept = await crew.GetFromJsonAsync<JsonElement>(task);
        Assert.Equal(taskCode, beforeAccept.GetProperty("taskCode").GetString());
        Assert.Contains(beforeAccept.GetProperty("actions").EnumerateArray(), entry => entry.GetString() == "ACCEPT");
        var bundleUrl = task + $"/bundle?assignmentId={assignmentId}";
        using var blockedBundle = await crew.GetAsync(bundleUrl);
        Assert.Equal(HttpStatusCode.Conflict, blockedBundle.StatusCode);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskRoutes SET GeometryVersion = N'new-route-version',
                Centerline = N'[[106.8,10.77],[106.802,10.77]]'
            WHERE ProjectId = {seeded.ProjectId} AND Id = {seeded.RouteId}
            """);
        var acceptKey = Guid.NewGuid();
        using var direct = await Post(crew, task + "/accept", new CrewTaskAcceptInput(assignmentId, deviceId), Tag(offered));
        await AssertProblem(direct, HttpStatusCode.Conflict, "preparation_required");
        var prepared = await CrewPreparationTestClient.Download(crew, task, assignmentId, deviceId);
        Assert.Empty(prepared.Files);
        var acceptRequest = prepared.Request;
        using var wrongDevice = await Post(crew, task + "/accept", new CrewTaskAcceptInput(assignmentId, Guid.NewGuid()), Tag(offered));
        await AssertProblem(wrongDevice, HttpStatusCode.UnprocessableEntity, "validation_error");
        using var accepted = await Post(crew, task + "/accept", acceptRequest, Tag(offered), acceptKey);
        var activated = await Body(accepted, HttpStatusCode.OK);
        Assert.Equal("ACCEPTED", activated.GetProperty("state").GetString());
        using var replay = await Post(crew, task + "/accept", acceptRequest, Tag(offered), acceptKey);
        Assert.Equal(Tag(accepted), Tag(replay));
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));

        var bundle = await crew.GetFromJsonAsync<JsonElement>(bundleUrl);
        Assert.Equal(assignmentId, bundle.GetProperty("task").GetProperty("assignmentId").GetGuid());
        foreach (var name in new[] { "snapshotId", "timeAnchorId", "serverTime", "deviceId", "round" })
            Assert.Equal(bundle.GetProperty(name).ToString(), activated.GetProperty(name).ToString());
        Assert.Equal(revisionId, bundle.GetProperty("policy").GetProperty("revisionId").GetGuid());
        Assert.Equal(6, bundle.GetProperty("policy").GetProperty("rules").GetArrayLength());
        Assert.Equal("route-g1", bundle.GetProperty("route").GetProperty("geometryVersion").GetString());
        Assert.Equal(106.7, bundle.GetProperty("route").GetProperty("centerline")[0][0].GetDouble());
        Assert.Equal(seeded.SectionIds, bundle.GetProperty("route").GetProperty("sections").EnumerateArray()
            .Select(section => section.GetProperty("sectionId").GetGuid()));
        Assert.Empty(bundle.GetProperty("defects").EnumerateArray());
        Assert.Equal(deadline, bundle.GetProperty("roundDueAt").GetDateTimeOffset());
        Assert.Equal(deviceId, bundle.GetProperty("deviceId").GetGuid());
        Assert.NotEqual(Guid.Empty, bundle.GetProperty("snapshotId").GetGuid());
        foreach (var phase in new[] { "observation", "measurement", "repairBefore", "repairAfter" })
        {
            Assert.Equal(3, bundle.GetProperty("photoRules").GetProperty(phase + "Min").GetInt32());
            Assert.Equal(5, bundle.GetProperty("photoRules").GetProperty(phase + "Max").GetInt32());
        }
        Assert.NotEqual(Guid.Empty, bundle.GetProperty("timeAnchorId").GetGuid());
        var again = await crew.GetFromJsonAsync<JsonElement>(bundleUrl);
        Assert.Equal(bundle.GetProperty("snapshotId").GetGuid(), again.GetProperty("snapshotId").GetGuid());
        Assert.Equal(bundle.GetProperty("timeAnchorId").GetGuid(), again.GetProperty("timeAnchorId").GetGuid());
        using var denied = await otherCrew.GetAsync(bundleUrl);
        await AssertProblem(denied, HttpStatusCode.NotFound, "not_found");
        Assert.Equal(draft.Id, await Holder(db, seeded.ProjectId, seeded.RouteId));

        var completeUrl = task + "/complete";
        var completion = new CrewTaskCompleteInput(assignmentId, [], true, null, bundle.GetProperty("serverTime").GetDateTimeOffset());
        using var missing = await Post(crew, completeUrl, completion with { ZeroFindings = false }, Tag(accepted));
        await AssertProblem(missing, HttpStatusCode.Conflict, "results_missing");
        Assert.Equal(draft.Id, await Holder(db, seeded.ProjectId, seeded.RouteId));

        var completeKey = Guid.NewGuid();
        using var completed = await Post(crew, completeUrl, completion, Tag(accepted), completeKey);
        var completionResult = await Body(completed, HttpStatusCode.OK);
        Assert.Equal("COMPLETED", completionResult.GetProperty("state").GetString());
        Assert.True(completionResult.GetProperty("routeReleased").GetBoolean());
        Assert.Equal(0, await CountHolds(db, seeded.ProjectId));
        var receivedAt = completionResult.GetProperty("timing").GetProperty("receivedAt").GetDateTimeOffset();
        Assert.Equal(receivedAt, await db.Database.SqlQuery<DateTimeOffset>($"""
            SELECT ReleasedAt AS [Value] FROM dbo.ProjectFastTrackPolicyPins
            WHERE ProjectId = {seeded.ProjectId} AND TaskId = {draft.Id} AND ReleasedAt IS NOT NULL
            """).SingleAsync());

        var next = await Draft(pm, seeded.Tasks, input);
        using var nextOffer = await Post(pm, seeded.Tasks + $"/{next.Id}/assign",
            new CrewTaskAssignInput(seeded.CrewB.Id, revisionId), next.Tag);
        await Body(nextOffer, HttpStatusCode.OK);
        using var completionReplay = await Post(crew, completeUrl, completion, Tag(accepted), completeKey);
        var replayResult = await Body(completionReplay, HttpStatusCode.OK);
        Assert.Equal(Tag(completed), Tag(completionReplay));
        Assert.Equal("true", Assert.Single(completionReplay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(receivedAt, replayResult.GetProperty("timing").GetProperty("receivedAt").GetDateTimeOffset());
        Assert.Equal(next.Id, await Holder(db, seeded.ProjectId, seeded.RouteId));
    }

    [Fact]
    public async Task SameRouteOffersRaceAndTheWinningAssignmentCanTransferOnceAfterDecline()
    {
        await using var db = fixture.CreateDbContext();
        var seeded = await Seed(db);
        var clock = new AssignmentTestClock(DateTimeOffset.UtcNow);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString,
            configureTestServices: services => services.AddSingleton<TimeProvider>(clock));
        using var pm = await WebCookieTestClient.Login(factory, seeded.Manager.Email!);
        var anotherManager = await User(UserRoleCode.ProjectManager);
        db.Add(Membership(seeded.ProjectId, anotherManager));
        await db.SaveChangesAsync();
        using var otherPm = await WebCookieTestClient.Login(factory, anotherManager.Email!);
        using var crewA = await AndroidLogin(factory, seeded.CrewA);
        using var crewB = await AndroidLogin(factory, seeded.CrewB);
        var revisionId = await PublishPolicy(pm, seeded.ProjectId);
        var input = new CrewTaskDraftInput("SURVEY", seeded.RouteId, [], [], clock.Now.AddMinutes(2));
        var first = await Draft(pm, seeded.Tasks, input);
        var second = await Draft(pm, seeded.Tasks, input);
        var another = await Draft(pm, seeded.Tasks, input with { RouteId = seeded.OtherRouteId });
        var offerRequest = new CrewTaskAssignInput(seeded.CrewA.Id, revisionId);

        var raced = await Task.WhenAll(
            Post(pm, seeded.Tasks + $"/{first.Id}/assign", offerRequest, first.Tag),
            Post(otherPm, seeded.Tasks + $"/{second.Id}/assign", offerRequest, second.Tag));
        using var winner = Assert.Single(raced.Where(response => response.StatusCode == HttpStatusCode.OK));
        using var loser = Assert.Single(raced.Where(response => response.StatusCode == HttpStatusCode.Conflict));
        var offered = await Body(winner, HttpStatusCode.OK);
        var winnerId = offered.GetProperty("taskId").GetGuid();
        var oldAssignment = offered.GetProperty("assignmentId").GetGuid();
        var conflict = await AssertProblem(loser, HttpStatusCode.Conflict, "route_busy");
        Assert.Equal(winnerId, conflict.GetProperty("heldByTaskId").GetGuid());
        Assert.Equal(offered.GetProperty("taskCode").GetString(), conflict.GetProperty("heldByTaskCode").GetString());
        Assert.Equal(winnerId, await Holder(db, seeded.ProjectId, seeded.RouteId));
        using var otherOffer = await Post(pm, seeded.Tasks + $"/{another.Id}/assign", offerRequest, another.Tag);
        await Body(otherOffer, HttpStatusCode.OK);
        Assert.Equal(another.Id, await Holder(db, seeded.ProjectId, seeded.OtherRouteId));

        var task = seeded.Tasks + "/" + winnerId;
        using var declined = await Post(crewA, task + "/decline", new CrewTaskDeclineInput(oldAssignment, "Unavailable"), Tag(winner));
        await Body(declined, HttpStatusCode.OK);
        using var sameCrew = await Post(pm, task + "/reassign", new CrewTaskReassignInput(seeded.CrewA.Id, true), Tag(declined));
        await AssertProblem(sameCrew, HttpStatusCode.UnprocessableEntity, "invalid_crew");
        using var transferred = await Post(pm, task + "/reassign", new CrewTaskReassignInput(seeded.CrewB.Id, true), Tag(declined));
        var replacement = await Body(transferred, HttpStatusCode.OK);
        Assert.Equal(seeded.CrewB.Id, replacement.GetProperty("crewId").GetGuid());
        Assert.Equal(offered.GetProperty("taskCode").GetString(), replacement.GetProperty("taskCode").GetString());
        Assert.Equal(1, replacement.GetProperty("transferCount").GetInt32());
        Assert.Equal(revisionId, replacement.GetProperty("revisionId").GetGuid());
        var replacementAssignment = replacement.GetProperty("assignmentId").GetGuid();
        Assert.NotEqual(oldAssignment, replacementAssignment);
        var replacementView = await crewB.GetFromJsonAsync<JsonElement>(task);
        Assert.Equal("ACCEPT", Assert.Single(replacementView.GetProperty("actions").EnumerateArray()).GetString());
        using var oldCrew = await crewA.GetAsync(task);
        await AssertProblem(oldCrew, HttpStatusCode.Conflict, "assignment_revoked");
        using var exhausted = await Post(pm, task + "/reassign", new CrewTaskReassignInput(seeded.CrewA.Id, true), Tag(transferred));
        await AssertProblem(exhausted, HttpStatusCode.Conflict, "transfer_exhausted");
        Assert.Equal(winnerId, await Holder(db, seeded.ProjectId, seeded.RouteId));

        const string extensionReason = "Crew needs more time to reach the route";
        var deadline = new CrewTaskDeadlineInput(clock.Now.AddHours(1), extensionReason);
        using var early = await Post(pm, task + "/deadline", deadline, Tag(transferred));
        await AssertProblem(early, HttpStatusCode.UnprocessableEntity, "invalid_scope");

        var device = await RegisterDevice(crewB, seeded.ProjectId, seeded.CrewB.Id);
        var prepared = await CrewPreparationTestClient.Download(crewB, task, replacementAssignment, device);
        clock.Now = clock.Now.AddMinutes(3);
        using var expired = await Post(crewB, task + "/accept", prepared.Request, Tag(transferred));
        await AssertProblem(expired, HttpStatusCode.UnprocessableEntity, "validation_error");
        var overdue = await pm.GetFromJsonAsync<JsonElement>(task);
        Assert.True(overdue.GetProperty("overdue").GetBoolean());
        Assert.Equal(winnerId, await Holder(db, seeded.ProjectId, seeded.RouteId));

        using var extended = await Post(pm, task + "/deadline", deadline, Tag(transferred));
        var extension = await Body(extended, HttpStatusCode.OK);
        Assert.Equal(input.EndsAt, extension.GetProperty("previousEndsAt").GetDateTimeOffset());
        Assert.Equal(deadline.EndsAt, extension.GetProperty("endsAt").GetDateTimeOffset());
        Assert.Equal(1, extension.GetProperty("transferCount").GetInt32());
        Assert.Equal(revisionId, extension.GetProperty("revisionId").GetGuid());
        Assert.False(extension.GetProperty("routeReleased").GetBoolean());

        var updated = await pm.GetFromJsonAsync<JsonElement>(task);
        Assert.False(updated.GetProperty("overdue").GetBoolean());
        Assert.Equal(replacementAssignment, updated.GetProperty("assignmentId").GetGuid());
        var deadlineEvent = Assert.Single(updated.GetProperty("history").EnumerateArray(),
            entry => entry.GetProperty("action").GetString() == "Deadline");
        using var detail = JsonDocument.Parse(deadlineEvent.GetProperty("detail").GetString()!);
        Assert.Equal(extensionReason, detail.RootElement.GetProperty("reason").GetString());
        using var stale = await Post(crewB, task + "/accept", prepared.Request, Tag(extended));
        await AssertProblem(stale, HttpStatusCode.Conflict, "preparation_invalid");
        var fresh = await CrewPreparationTestClient.Download(crewB, task, replacementAssignment, device);
        using var accepted = await Post(crewB, task + "/accept", fresh.Request, Tag(extended));
        await Body(accepted, HttpStatusCode.OK);
        Assert.Equal(winnerId, await Holder(db, seeded.ProjectId, seeded.RouteId));
    }

    [Fact]
    public async Task B4FieldReassignmentCarriesOnePointThroughCrewSubmissionReviewAndConclusion()
    {
        await using var db = fixture.CreateDbContext();
        var seeded = await Seed(db);
        await B4VerificationSchema.EnsureAsync(fixture);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B3.captures.sql")));
        var owner = await User(UserRoleCode.Reporter);
        var now = DateTimeOffset.UtcNow;
        var section = await db.RoadSectionVersions.SingleAsync(s => s.RoadSectionId == seeded.SectionIds[0]);
        async Task<(Report Report, IncidentCase Case, ReporterVerificationPoint Point)> AddPoint()
        {
            var refs = new List<VerifiedEvidenceReference>();
            for (var i = 0; i < 2; i++)
            {
                var fileId = Guid.NewGuid();
                var key = $"uploads/{fileId:N}";
                var hash = CrewPreparationTestClient.Hash(fileId.ToByteArray());
                var upload = UploadSession.Create(Guid.NewGuid(), fileId, owner.Id, key, "REPORT_PHOTO", "image/jpeg", 16, hash, 1024, now.AddHours(1));
                db.AddRange(StoredFile.Create(fileId, key, "report.jpg", "image/jpeg", 16, hash, owner.Id, now, null),
                    FileScope.CreatePrivate(Guid.NewGuid(), fileId, owner.Id, now), upload);
                db.Entry(upload).Property(u => u.Status).CurrentValue = UploadSessionStatus.Verified;
                await db.SaveChangesAsync();
                refs.Add(VerifiedEvidenceReference.Create(Guid.NewGuid(), fileId, Convert.ToBase64String(upload.RowVersion), owner.Id,
                    EvidenceCaptureMetadata.Create(now, EvidenceLocationSource.Capture, 10.77m, 106.701m, 6)));
            }
            var report = Report.Create(Guid.NewGuid(), owner.Id, "Inspect this point", now, refs);
            var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
            incident.AssignProject(seeded.ProjectId, "Location checked", now);
            db.AddRange(report, incident, new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
            db.Entry(report).Property<long>("Revision").CurrentValue = 1;
            db.Entry(incident).Property<long>("Revision").CurrentValue = 1;
            await db.SaveChangesAsync();
            var point = new ReporterVerificationPoint
            {
                Id = Guid.NewGuid(),
                CaseId = incident.Id,
                ReportId = report.Id,
                ProjectId = seeded.ProjectId,
                RoadSectionVersionId = section.Id,
                EvidenceId = refs[0].EvidenceId,
                CreatedAt = now,
                ReportVersion = Convert.ToBase64String(db.Entry(report).Property<byte[]>("RowVersion").CurrentValue!),
                Latitude = 10.77m,
                Longitude = 106.701m,
                AccuracyMeters = 6
            };
            db.Add(point);
            await db.SaveChangesAsync();
            return (report, incident, point);
        }

        var (report, incident, point) = await AddPoint();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString,
            configureTestServices: CrewPreparationTestClient.UseStorage);
        using var pm = await WebCookieTestClient.Login(factory, seeded.Manager.Email!);
        using var crew = await AndroidLogin(factory, seeded.CrewB);
        var device = await RegisterDevice(crew, seeded.ProjectId, seeded.CrewB.Id);
        var revision = await PublishPolicy(pm, seeded.ProjectId);
        var inbox = await pm.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{seeded.ProjectId}/verification-inbox");
        var item = inbox.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("pointId").GetGuid() == point.Id);
        Assert.Equal(seeded.RouteId, item.GetProperty("routeId").GetGuid());
        Assert.Equal(section.Id, item.GetProperty("roadSectionVersionId").GetGuid());
        var input = new CrewTaskDraftInput("FIELD", seeded.RouteId, [], [new(point.Id, incident.Id, report.Id, null)], now.AddDays(1));
        using var wrong = await Post(pm, seeded.Tasks, input with { VerificationTargets = [new(point.EvidenceId, incident.Id, report.Id, null)] });
        await AssertProblem(wrong, HttpStatusCode.UnprocessableEntity, "invalid_scope");
        // Equal route, deadline and target count must not collapse distinct W19 snapshots.
        foreach (var additional in new[] { await AddPoint(), await AddPoint() })
        {
            CrewTaskTargetInput[] expected = [input.VerificationTargets[0],
                new(additional.Point.Id, additional.Case.Id, additional.Report.Id, null)];
            var pair = await Draft(pm, seeded.Tasks, input with { VerificationTargets = expected });
            using var read = await pm.GetAsync(seeded.Tasks + "/" + pair.Id);
            var snapshot = await Body(read, HttpStatusCode.OK);
            Assert.Equal(pair.Tag, Tag(read));
            Assert.Equal("DRAFT", snapshot.GetProperty("state").GetString());
            var targets = snapshot.GetProperty("verificationTargets").EnumerateArray().ToArray();
            Assert.Equal(expected.Length, targets.Length);
            foreach (var source in expected)
            {
                var saved = Assert.Single(targets, t => t.GetProperty("pointId").GetGuid() == source.PointId);
                Assert.Equal(3, saved.EnumerateObject().Count());
                Assert.Equal(source.CaseId, saved.GetProperty("caseId").GetGuid());
                Assert.Equal(source.ReportId, saved.GetProperty("reportId").GetGuid());
            }
        }
        var draft = await Draft(pm, seeded.Tasks, input);
        var task = seeded.Tasks + "/" + draft.Id;
        using var first = await Post(pm, task + "/assign", new CrewTaskAssignInput(seeded.CrewA.Id, revision), draft.Tag);
        var old = (await Body(first, HttpStatusCode.OK)).GetProperty("assignmentId").GetGuid();
        using var previous = await AndroidLogin(factory, seeded.CrewA);
        var previousDevice = await RegisterDevice(previous, seeded.ProjectId, seeded.CrewA.Id);
        var discarded = await CrewPreparationTestClient.Download(previous, task, old, previousDevice);
        using var transfer = await Post(pm, task + "/reassign", new CrewTaskReassignInput(seeded.CrewB.Id, true), Tag(first));
        var assignment = (await Body(transfer, HttpStatusCode.OK)).GetProperty("assignmentId").GetGuid();
        using var revoked = await Post(previous, task + "/accept", discarded.Request, Tag(first));
        await AssertProblem(revoked, HttpStatusCode.Conflict, "assignment_revoked");
        using var expiredLink = await discarded.ReadFirstAgain(previous);
        await AssertProblem(expiredLink, HttpStatusCode.Conflict, "assignment_revoked");
        var prepared = await CrewPreparationTestClient.Download(crew, task, assignment, device);
        Assert.Equal(2, prepared.Files.Length);
        var card = await crew.GetFromJsonAsync<JsonElement>(task);
        Assert.False(card.TryGetProperty("verificationTargets", out _));
        Assert.Equal(1, card.GetProperty("verificationTargetCount").GetInt32());
        using var missingHeader = await crew.GetAsync(task + "/evidence/" + prepared.Files[0].FileId);
        await AssertProblem(missingHeader, HttpStatusCode.Conflict, "assignment_revoked");
        using var otherAccount = await prepared.ReadFirstAgain(previous);
        await AssertProblem(otherAccount, HttpStatusCode.Conflict, "preparation_invalid");
        using var duplicate = await Post(crew, task + "/accept", prepared.Request with
        { PreparedFiles = [prepared.Files[0], prepared.Files[0]] }, Tag(transfer));
        await AssertProblem(duplicate, HttpStatusCode.Conflict, "preparation_incomplete");
        using var incomplete = await Post(crew, task + "/accept", prepared.Request with { PreparedFiles = prepared.Files[..1] }, Tag(transfer));
        await AssertProblem(incomplete, HttpStatusCode.Conflict, "preparation_incomplete");
        using var badDigest = await Post(crew, task + "/accept", prepared.Request with
        {
            PreparedFiles = [prepared.Files[0] with { Sha256 = new string('0', 64) }, prepared.Files[1]]
        }, Tag(transfer));
        await AssertProblem(badDigest, HttpStatusCode.Conflict, "preparation_invalid");
        var acceptKey = Guid.NewGuid();
        using var accepted = await Post(crew, task + "/accept", prepared.Request, Tag(transfer), acceptKey);
        var activation = await Body(accepted, HttpStatusCode.OK);
        prepared.Verify(activation);
        using var acceptedReplay = await Post(crew, task + "/accept", prepared.Request, Tag(transfer), acceptKey);
        prepared.Verify(await Body(acceptedReplay, HttpStatusCode.OK));
        var bundle = await crew.GetFromJsonAsync<JsonElement>(task + $"/bundle?assignmentId={assignment}");
        Assert.Equal(point.Id, Assert.Single(bundle.GetProperty("verificationTargets").EnumerateArray()).GetProperty("pointId").GetGuid());
        Assert.Equal(2, bundle.GetProperty("evidenceRefs").GetArrayLength());
        var capture = new CrewTaskCaptureAdmissionInput(assignment, device, bundle.GetProperty("snapshotId").GetGuid(),
            revision, bundle.GetProperty("timeAnchorId").GetGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "BEFORE",
            DateTimeOffset.UtcNow, new string('a', 64));
        var registration = await db.Set<OfflineDeviceRegistration>().SingleAsync(r => r.DeviceId == device);
        var seed = new CrewCaptureAdmissionHttpTests.Seed(seeded.ProjectId, draft.Id, seeded.CrewB.Id, seeded.CrewB.Email!,
            seeded.Manager.Email!, registration.Id, capture);
        var before = new List<CrewResultPhotoInput>();
        for (var i = 0; i < 3; i++)
            before.Add(await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, seed, capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ChecksumSha256 = new string((char)('a' + i), 64)
            }, UploadSessionStatus.Verified));
        var batch = new
        {
            capture.AssignmentId,
            capture.DeviceId,
            capture.SnapshotId,
            capture.RevisionId,
            capture.TimeAnchorId,
            batchId = Guid.NewGuid(),
            entries = new[] { new { capture.ClientResultId, kind = "VERIFICATION", verificationTargetId = point.Id,
                before, outcome = "NO_DEFECT", note = "Surface intact" } }
        };
        using var submitted = await Post(crew, task + "/result-batches", batch);
        var receipt = (await Body(submitted, HttpStatusCode.OK)).GetProperty("receipts")[0];
        Assert.Equal("ACCEPTED", receipt.GetProperty("status").GetString());
        var result = receipt.GetProperty("resultId").GetGuid();
        var results = $"/api/v1/projects/{seeded.ProjectId}/results";
        var row = (await pm.GetFromJsonAsync<JsonElement>($"{results}?taskId={draft.Id}")).GetProperty("items")[0];
        Assert.Equal(point.Id, row.GetProperty("pointId").GetGuid());
        Assert.Equal("NO_DEFECT", row.GetProperty("outcome").GetString());
        Assert.Equal("Surface intact", row.GetProperty("note").GetString());
        var url = $"/api/v1/cases/{incident.Id}/verification";
        Assert.False((await pm.GetFromJsonAsync<JsonElement>(url)).GetProperty("ready").GetBoolean());
        using var review = await Post(pm, $"{results}/{result}/review", new { decision = "ACCEPT", reason = "Inspected all photographs" },
            "\"" + row.GetProperty("version").GetString() + "\"");
        await Body(review, HttpStatusCode.OK);
        var view = await pm.GetFromJsonAsync<JsonElement>(url);
        Assert.True(view.GetProperty("ready").GetBoolean());
        Assert.Equal(report.Id, view.GetProperty("reports")[0].GetProperty("reportId").GetGuid());
        using var final = await Post(pm, $"/api/v1/cases/{incident.Id}/conclusions", new
        {
            outcome = "NO_DEFECT",
            defectIds = Array.Empty<Guid>(),
            evidenceIds = view.GetProperty("evidenceIds"),
            reason = "Checked"
        }, "\"" + view.GetProperty("version").GetString() + "\"");
        await Body(final, HttpStatusCode.OK);
        var history = await db.Set<ReporterFieldSource>().OrderBy(r => r.Revision).ToArrayAsync();
        Assert.Equal(2, history.Length);
        Assert.Null(history[0].ResultId);
        Assert.Equal(result, history[1].ResultId);
        Assert.Equal(assignment, history[1].AssignmentId);
    }

    [Fact]
    public async Task MeasureHasOneDefectAndOnlyOneRegisteredDeviceCanActivateIt()
    {
        await using var db = fixture.CreateDbContext();
        var seeded = await Seed(db);
        var section = await db.RoadSectionVersions.SingleAsync(s => s.RoadSectionId == seeded.SectionIds[0]);
        var defect = Defect.Create(Guid.NewGuid(), seeded.ProjectId, section.Id, null, "POTHOLE", null,
            DefectSeverity.Low, DefectStatus.Verified, section.Geometry.Factory.CreatePoint(
                RoadGuardSystem.Repositories.Spatial.Wgs84MetricProjection.Project(106.7005, 10.77, 32648)!), DateTimeOffset.UtcNow);
        db.Defects.Add(defect);
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seeded.Manager.Email!);
        using var crew = await AndroidLogin(factory, seeded.CrewA);
        var revision = await PublishPolicy(pm, seeded.ProjectId);
        var draft = await Draft(pm, seeded.Tasks, new("MEASURE", seeded.RouteId, [defect.Id], [], DateTimeOffset.UtcNow.AddHours(5)));
        var task = seeded.Tasks + "/" + draft.Id;
        using var offered = await Post(pm, task + "/assign", new CrewTaskAssignInput(seeded.CrewA.Id, revision), draft.Tag);
        var assignment = (await Body(offered, HttpStatusCode.OK)).GetProperty("assignmentId").GetGuid();
        var first = await RegisterDevice(crew, seeded.ProjectId, seeded.CrewA.Id);
        var second = await RegisterDevice(crew, seeded.ProjectId, seeded.CrewA.Id);
        var a = await CrewPreparationTestClient.Download(crew, task, assignment, first);
        var b = await CrewPreparationTestClient.Download(crew, task, assignment, second);
        using var swapped = await Post(crew, task + "/accept", a.Request with { DeviceId = second }, Tag(offered));
        await AssertProblem(swapped, HttpStatusCode.Conflict, "preparation_invalid");
        var raced = await Task.WhenAll(Post(crew, task + "/accept", a.Request, Tag(offered)),
            Post(crew, task + "/accept", b.Request, Tag(offered)));
        using var win = Assert.Single(raced, r => r.IsSuccessStatusCode);
        using var denied = Assert.Single(raced, r => !r.IsSuccessStatusCode);
        await AssertProblem(denied, HttpStatusCode.Conflict, "assignment_revoked");
        var card = await crew.GetFromJsonAsync<JsonElement>(task);
        Assert.Equal(1, card.GetProperty("defectCount").GetInt32());
        Assert.Equal(0, card.GetProperty("verificationTargetCount").GetInt32());
    }

    private async Task<Scenario> Seed(RoadGuardDbContext db)
    {
        if (await db.Database.SqlQueryRaw<int>(
                "SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTasks', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]").SingleAsync() == 0)
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B1.schema.sql")));
            await CrewTaskRouteTestData.InstallSchema(db);
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B2.schema.sql")));
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B3.schema.sql")));
            await transaction.CommitAsync();
        }
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-PM13-Codes.sql")));
        await FixedDefectCatalogFixture.SeedAsync(db);

        var pm = await User(UserRoleCode.ProjectManager);
        var crewA = await User(UserRoleCode.RepairCrew);
        var crewB = await User(UserRoleCode.RepairCrew);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Crew assignment", null, null, null, null, DateTimeOffset.UtcNow);
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, pm.Id, Since),
            Membership(project.Id, crewA), Membership(project.Id, crewB));
        await db.SaveChangesAsync();
        var route = Guid.NewGuid();
        var otherRoute = Guid.NewGuid();
        var sections = await CrewTaskRouteTestData.SeedSections(db, project.Id);
        await CrewTaskRouteTestData.SeedRoute(db, project.Id, route, "route-g1", sections);
        var otherSections = await CrewTaskRouteTestData.SeedSections(db, project.Id);
        await CrewTaskRouteTestData.SeedRoute(db, project.Id, otherRoute, "other-route-g1", otherSections);
        return new(project.Id, route, otherRoute, sections.Select(section => section.Id).ToArray(), pm, crewA, crewB);
    }

    private Task<ApplicationUser> User(UserRoleCode role) => fixture.CreateUserAsync($"b2-assignment-{Guid.NewGuid():N}", "Current1!", role);

    private static ProjectMember Membership(Guid project, ApplicationUser user) => new()
    {
        Id = Guid.NewGuid(),
        ProjectId = project,
        UserId = user.Id,
        RoleCode = user.RoleCode,
        Status = ProjectMemberStatus.Active,
        ValidFrom = Since
    };

    private static async Task<HttpClient> AndroidLogin(AuthenticationWebApplicationFactory factory, ApplicationUser crew)
    {
        var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var login = await client.PostAsJsonAsync("/api/v1/auth/android/login", new { email = crew.Email, password = "Current1!" });
        var auth = await Body(login, HttpStatusCode.OK);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<Guid> RegisterDevice(HttpClient client, Guid project, Guid actor)
    {
        var deviceId = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(actor, deviceId.ToString("D"));
        var registration = new OfflineDeviceRegisterInput(deviceId, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey);
        using var response = await Post(client, $"/api/v1/projects/{project}/offline/devices", registration);
        await Body(response, HttpStatusCode.Created);
        return deviceId;
    }

    private static async Task<Guid> PublishPolicy(HttpClient pm, Guid project)
    {
        var path = $"/api/v1/projects/{project}/fast-track-policies/drafts";
        var rules = FixedDefectCatalog.Codes.Select(code =>
            new ProjectFastTrackPolicyRule(code, code == "REPAIR_PATCH" ? "OBSERVE" : "NORMAL_ONLY")).ToArray();
        using var draft = await Post(pm, path, new ProjectFastTrackPolicyDraftRequest(null, rules, []));
        var id = (await Body(draft, HttpStatusCode.Created)).GetProperty("draftId").GetGuid();
        using var published = await Post(pm, path + $"/{id}/publish", new ProjectFastTrackPolicyPublishRequest(null, "Publish baseline"), Tag(draft));
        return (await Body(published, HttpStatusCode.Created)).GetProperty("revisionId").GetGuid();
    }

    private static async Task<(Guid Id, string Tag)> Draft(HttpClient pm, string path, CrewTaskDraftInput input)
    {
        using var response = await Post(pm, path, input);
        var draft = await Body(response, HttpStatusCode.Created);
        Assert.Equal("DRAFT", draft.GetProperty("state").GetString());
        return (draft.GetProperty("taskId").GetGuid(), Tag(response));
    }

    private static Task<int> CountHolds(RoadGuardDbContext db, Guid project) => db.Database.SqlQuery<int>($"""
        SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId = {project}
        """).SingleAsync();

    private static Task<Guid> Holder(RoadGuardDbContext db, Guid project, Guid route) => db.Database.SqlQuery<Guid>($"""
        SELECT TaskId AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId = {project} AND RouteId = {route}
        """).SingleAsync();

    private static string Tag(HttpResponseMessage response) => Assert.IsType<EntityTagHeaderValue>(response.Headers.ETag).ToString();

    private static async Task<HttpResponseMessage> Post(HttpClient client, string path, object payload, string? tag = null, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (tag is not null)
            request.Headers.IfMatch.ParseAdd(tag);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode status)
    {
        Assert.True(response.StatusCode == status,
            $"Expected {(int)status}, received {(int)response.StatusCode}. {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static async Task<JsonElement> AssertProblem(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await Body(response, status);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(code, problem.GetProperty("code").GetString());
        return problem;
    }

    private sealed class AssignmentTestClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed record Scenario(Guid ProjectId, Guid RouteId, Guid OtherRouteId, Guid[] SectionIds, ApplicationUser Manager,
        ApplicationUser CrewA, ApplicationUser CrewB)
    {
        internal string Tasks => $"/api/v1/projects/{ProjectId}/crew-tasks";
    }
}
