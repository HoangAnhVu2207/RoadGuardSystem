using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Offline;

public sealed partial class ND01OriginalWindowHttpTests
{
    private static async Task AcceptSignedResult(AuthenticationWebApplicationFactory factory, RoadGuardDbContext db,
        ND01OriginalWindowFixture.State state, string pmName, HttpClient crew, HttpClient supervisor, HttpClient pm,
        string itemPath, string taskPath, string execution, RepairAttemptReviewInput original, bool reconciled = false, bool signedStart = true, bool signedFinish = true)
    {
        var basis = reconciled ? FastTrackOfflineAcceptance.ReconciledPolicy : FastTrackOfflineAcceptance.Policy;
        var availabilityName = reconciled ? "reconciledReview" : "offlineReview";
        var request = original with { FastTrackOfflineAcceptance = new(basis, true, true, true, true, reconciled ? true : null) };
        var version = (await Read(pm, itemPath)).GetProperty("version").GetString()!;
        var before = await Counts();
        var availability = (await Read(crew, taskPath)).GetProperty("repairContext").GetProperty("executionTime").GetProperty("fastTrack").GetProperty(availabilityName);
        Assert.True(availability.GetProperty("eligible").GetBoolean(), availability.GetRawText());
        Assert.Empty(availability.GetProperty("missingReasons").EnumerateArray());
        Assert.Equal(before, await Counts());
        var retrospectiveRepository = new RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository(db,
            new RoadGuardSystem.Repositories.Idempotency.IdempotencyOperationService(db), new ReviewClock(state.Expiry.AddMinutes(1)));
        var retrospective = await retrospectiveRepository.ReadItemAsync(state.Source.Pm, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.ProjectManager,
            state.Source.Project, state.Package, state.Item, false, default);
        var retrospectiveFacts = Assert.IsType<RoadGuardSystem.Repositories.Repairs.RepairItemFact>(retrospective.Value);
        Assert.Equal("EXPIRED", retrospectiveFacts.ExecutionTime!.FastTrack!.WindowState);
        Assert.True((reconciled ? retrospectiveFacts.ExecutionTime.FastTrack.ReconciledReview : retrospectiveFacts.ExecutionTime.FastTrack.OfflineReview)!.Eligible);
        if (reconciled)
            foreach (var missing in new bool?[] { null, false })
                Assert.Equal("validation_error", (await Call(pm, request with { FastTrackOfflineAcceptance = request.FastTrackOfflineAcceptance! with { TimingExceptionAcknowledged = missing } }, 400)).GetProperty("code").GetString());
        foreach (var invalid in new[] { request with { Reason = "ok" }, request with { Decision = "SUPPLEMENT" },
            request with { NormalOfflineAcceptance = new(NormalOfflineAcceptance.Policy, true, true, true) },
            request with { FastTrackOfflineAcceptance = request.FastTrackOfflineAcceptance! with { OriginalTimeUnverifiedAcknowledged = false } },
            request with { FastTrackOfflineAcceptance = request.FastTrackOfflineAcceptance! with { AuthorizationWindowReviewed = false } },
            request with { FastTrackOfflineAcceptance = request.FastTrackOfflineAcceptance! with { Basis = "force" } } })
            Assert.Equal("validation_error", (await Call(pm, invalid, 400)).GetProperty("code").GetString());
        Assert.Equal("concurrency_conflict", (await Call(pm, request, 409, token: Convert.ToBase64String(new byte[8]))).GetProperty("code").GetString());
        await Call(crew, request, 403); await Call(supervisor, request, 403);
        Assert.Equal(before, await Counts());
        // Source faults are confined to an isolated SQL transaction and always rolled back.
        foreach (var fault in new[] { "policy", "coverage", "membership", "evidence", "binding", "must-change-password", "role-disabled" })
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            if (fault == "policy")
            {
                var policyId = await db.Set<RepairFieldTaskBinding>().Where(x => x.ItemId == state.Item).Select(x => x.PolicyRevisionId).SingleAsync();
                var policy = await db.Set<RepairPolicyRevision>().Include(x => x.Revocations).SingleAsync(x => x.Id == policyId);
                policy.Revoke(Guid.NewGuid(), state.Source.Pm, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.ProjectManager, "Current policy revoked", DateTimeOffset.UtcNow);
                await db.SaveChangesAsync();
            }
            if (fault == "coverage") await db.Warranties.Where(x => x.ProjectId == state.Source.Project).ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, RoadGuardSystem.aBusinessObjects.Commons.WarrantyStatus.Suspended));
            if (fault == "membership") await db.ProjectMembers.Where(x => x.ProjectId == state.Source.Project && x.UserId == state.Source.Crew).ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, RoadGuardSystem.aBusinessObjects.Commons.ProjectMemberStatus.Ended));
            if (fault == "must-change-password") await db.Users.Where(x => x.Id == state.Source.Crew).ExecuteUpdateAsync(x => x.SetProperty(v => v.MustChangePassword, true));
            if (fault == "role-disabled") await db.Roles.Where(x => x.Code == RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.RepairCrew).ExecuteUpdateAsync(x => x.SetProperty(v => v.IsActive, false));
            if (fault == "evidence") await db.UploadSessions.Where(x => x.OwnerUserId == state.Source.Crew && x.Purpose == "AFTER").ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, RoadGuardSystem.aBusinessObjects.Commons.UploadSessionStatus.Failed));
            if (fault == "binding") await db.FieldInspectionAssignments.Where(x => x.Id == state.First.AssignmentId).ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, RoadGuardSystem.aBusinessObjects.Commons.FieldInspectionAssignmentStatus.Ended).SetProperty(v => v.EndedAt, DateTimeOffset.UtcNow).SetProperty(v => v.Reason, "Isolated reassignment test"));
            // Repository source check uses the same owned SQL connection/transaction, while HTTP must not block on its locks.
            var repository = new RoadGuardSystem.Repositories.Implementations.Repairs.RepairWorkflowRepository(db,
                new RoadGuardSystem.Repositories.Idempotency.IdempotencyOperationService(db), TimeProvider.System);
            var read = await repository.ReadItemAsync(state.Source.Pm, RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.ProjectManager,
                state.Source.Project, state.Package, state.Item, false, default);
            Assert.Equal(200, read.Status);
            var facts = Assert.IsType<RoadGuardSystem.Repositories.Repairs.RepairItemFact>(read.Value);
            Assert.False(facts.ExecutionTime!.FastTrack!.OfflineReview!.Eligible);
            Assert.NotEmpty(facts.ExecutionTime.FastTrack.OfflineReview.MissingReasons);
            await transaction.RollbackAsync(); db.ChangeTracker.Clear();
        }
        using var web = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(pmName));
        var csrf = web.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); await Call(web, request, 403);
        web.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid"); await Call(web, request, 403);
        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); web.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf);
        Assert.Equal(before, await Counts());
        var key = Guid.NewGuid().ToString();
        var competing = await Task.WhenAll(Send(web, request, key), Send(pm, request, key));
        Assert.Equal(new[] { HttpStatusCode.OK, HttpStatusCode.Created }, competing.Select(x => x.StatusCode).Order().ToArray());
        var accepted = await Wire(competing.Single(x => x.StatusCode == HttpStatusCode.Created), 201);
        Assert.Equal(accepted.GetRawText(), (await Wire(competing.Single(x => x.StatusCode == HttpStatusCode.OK), 200)).GetRawText());
        foreach (var result in competing) result.Dispose();
        var replay = await Call(pm, request, 200, key);
        Assert.Equal(accepted.GetRawText(), replay.GetRawText());
        Assert.Equal("Reviewed", (await Read(pm, itemPath)).GetProperty("state").GetString());
        var time = (await Read(crew, taskPath)).GetProperty("repairContext").GetProperty("executionTime");
        var decision = time.GetProperty("fastTrack").GetProperty("offlineReview").GetProperty("currentDecision");
        Assert.Equal(basis, decision.GetProperty("basis").GetString());
        if (reconciled) Assert.True(decision.GetProperty("timeReconciliation").GetProperty("timingExceptionRequired").GetBoolean());
        Assert.False(decision.GetProperty("originalTimeVerified").GetBoolean());
        Assert.Equal("NOT_VERIFIED", decision.GetProperty("executionTimeCompliance").GetString());
        Assert.Equal(accepted.GetProperty("reviewId").GetGuid(), decision.GetProperty("reviewId").GetGuid());
        Assert.Equal("INCOMPLETE", time.GetProperty("fastTrack").GetProperty("timeReadiness").GetString());
        foreach (var name in new[] { "start", "finish" })
        {
            var signedEvent = name == "start" ? signedStart : signedFinish;
            Assert.Equal(signedEvent ? "UNCERTAIN" : "VERIFIED_ONLINE", time.GetProperty(name).GetProperty("timeProvenance").GetString());
            Assert.Equal(signedEvent, time.GetProperty(name).GetProperty("verifiedOriginalAt").ValueKind == JsonValueKind.Null);
        }
        var history = await Read(pm, itemPath + "/history");
        var review = history.GetProperty("attemptReviews").EnumerateArray().Single();
        Assert.Equal(decision.GetRawText(), review.GetProperty("fastTrackOfflineAcceptance").GetRawText());
        var acceptedCount = await db.Set<RepairAttemptReview>().CountAsync(x => x.ItemId == state.Item);
        Assert.Equal(1, acceptedCount);
        Assert.Equal(1, await db.AuditLogs.CountAsync(x => x.EntityId == state.Item && x.EventType == "repair_attempt_reviewed"));
        using var final = await H5OfflinePositiveHttpTests.PostAsync(pm, itemPath + "/final-confirmation", new RepairDecisionInput("Final result confirmation with original offline time still unverified"), (await Read(pm, itemPath)).GetProperty("version").GetString());
        await Wire(final, 201);
        Assert.Equal("Confirmed", (await Read(pm, itemPath)).GetProperty("state").GetString());
        Assert.Equal(signedStart, (await db.Set<RepairExecutionStart>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item)).VerifiedOriginalAt is null);
        Assert.Equal(signedFinish, (await db.Set<RepairExecutionFinish>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item)).VerifiedOriginalAt is null);
        var confirmed = await Read(pm, itemPath);
        using var correction = await H5OfflinePositiveHttpTests.PostAsync(pm, itemPath + "/corrections", new
        {
            supersedesDecisionId = confirmed.GetProperty("effectiveDecisionId").GetGuid(),
            result = "UNREPAIRED",
            reason = "Reopen result while retaining original signed evidence review and unverified time",
            basis = new { text = "Current repair result needs correction", evidenceReferenceIds = Array.Empty<Guid>() }
        }, confirmed.GetProperty("version").GetString());
        await Wire(correction, 201);
        var afterCorrection = (await Read(pm, itemPath)).GetProperty("executionTime").GetProperty("fastTrack").GetProperty("offlineReview");
        Assert.Equal(JsonValueKind.Null, afterCorrection.GetProperty("currentDecision").ValueKind);
        Assert.Equal(decision.GetRawText(), (await Read(pm, itemPath + "/history")).GetProperty("attemptReviews")[0].GetProperty("fastTrackOfflineAcceptance").GetRawText());
        await db.ProjectMembers.Where(x => x.ProjectId == state.Source.Project && x.UserId == state.Source.Pm)
            .ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, RoadGuardSystem.aBusinessObjects.Commons.ProjectMemberStatus.Ended));
        await Call(pm, request, 403, key);

        async Task<string> Counts() => $"{await db.Set<RepairAttemptReview>().CountAsync(x => x.ItemId == state.Item)}:{await db.AuditLogs.CountAsync(x => x.EntityId == state.Item)}:{await db.Set<OfflineOperationResult>().CountAsync(x => x.ProjectId == state.Source.Project)}";
        async Task<JsonElement> Call(HttpClient actor, RepairAttemptReviewInput input, int status, string? keyValue = null, string? token = null)
        {
            using var result = await Send(actor, input, keyValue, token); return await Wire(result, status);
        }
        Task<HttpResponseMessage> Send(HttpClient actor, RepairAttemptReviewInput input, string? keyValue = null, string? token = null)
        {
            var message = new HttpRequestMessage(HttpMethod.Post, execution + "/attempts/reviews") { Content = JsonContent.Create(input) };
            message.Headers.Add("Idempotency-Key", keyValue ?? Guid.NewGuid().ToString()); message.Headers.TryAddWithoutValidation("If-Match", "\"" + (token ?? version) + "\"");
            return actor.SendAsync(message);
        }
    }

    private sealed class ReviewClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
