using Microsoft.OpenApi;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using System.Security.Cryptography;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using RoadGuardSystem.API.Workers;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Reports;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Services.Exports;
using Xunit;

namespace RoadGuardSystem.ApiTests.Repairs;

// Source fixture supplies retained Reporter/Defect lineage and test geometry only.
// Every package/proposal/approval/assignment below goes through production HTTP/DI.
public sealed class CloseoutNormalJourneyHttpTests : IAsyncLifetime
{
    // Global upload/export workers must share the lifetime of this case's object storage.
    // A class-wide SQL queue would retain jobs pointing to MinIO containers from prior cases.
    private readonly AuthenticationSqlServerFixture sql = new();
    public Task InitializeAsync() => sql.InitializeAsync();
    public Task DisposeAsync() => sql.DisposeAsync();

    [Fact]
    public Task PopulatedCollectionsFollowActualNormalProposalApprovalAssignmentAndCurrentAuthority() => Run(false);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task SignedOfflineEvidenceReviewRequiresExplicitBasisAndNormalSupervisorFinal(bool handover) => Run(true, handover);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task AnchoredOfflineEstimateNeverReplacesExplicitReviewOrSupervisorFinal(bool handover) => Run(true, handover, anchored: true);

    [Fact]
    public Task UnavailableContinuityDoesNotBlockNormalEvidenceReview() => Run(true, anchored: true, noContinuity: true);

    [Theory]
    [InlineData("BEFORE_CLAIMED_FINISH")]
    [InlineData("MISSING_AFTER")]
    [InlineData("NOT_VERIFIED")]
    public Task IncompleteOfflineAfterEvidenceCannotUseBusinessAcceptance(string invalidAfter) => Run(true, false, invalidAfter);

    private async Task Run(bool signedOffline, bool handover = false, string? invalidAfter = null, bool anchored = false, bool noContinuity = false)
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE [Defects] SET [Geometry]=geometry::Point(500000,0,32648) WHERE [Id]={source.Defect}");
        db.ChangeTracker.Clear();
        var expectedTiming = noContinuity ? "INSUFFICIENT" : "CONSISTENT_UNDER_ASSUMPTIONS";
        var timeline = anchored ? new AnchorClock(DateTimeOffset.UtcNow.AddMinutes(-2)) : null;
        await using var ownedMinio = signedOffline ? await OwnedWebMinio.StartAsync(createBucket: true) : null;
        var useMinio = signedOffline || MinioSmokeFactAttribute.IsConfigured();
        using var logs = new InMemoryLogProvider();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, allowExternalStorage: useMinio,
            loggerProvider: logs,
            configureTestServices: services =>
            {
                ownedMinio?.Configure(services);
                if (timeline is not null) services.AddSingleton<TimeProvider>(timeline);
                if (signedOffline)
                    foreach (var registration in services.Where(x => x.ServiceType == typeof(IHostedService) && x.ImplementationType == typeof(UploadVerificationWorker)).ToArray())
                        services.Remove(registration);

                // This journey drains the real dispatcher explicitly after assignment.
                var worker = services.Single(x => x.ServiceType == typeof(IHostedService)
                    && x.ImplementationType == typeof(H6NotificationWorker));
                services.Remove(worker);
                services.PostConfigure<ExportOptions>(options =>
                    options.UnicodeFontPath = Environment.GetEnvironmentVariable("RG_TEST_UNICODE_FONT") ?? options.UnicodeFontPath);
            });
        using var pm = await Client(source.Pm);
        using var supervisor = await Client(source.Supervisor);
        using var crew = await Client(source.Crew);
        var root = $"/api/v1/projects/{source.Project}/repair-packages";
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var created = await Send(pm, root, new
        {
            defectId = source.Defect,
            defectVersion,
            obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true,
                scope = new { physicalRoadId = source.Road, routeVersionId = source.Route, segmentSetId = source.Set,
                    fromMeters = 0, toMeters = 2, offsetFromMeters = 0, offsetToMeters = 1 }, reason = "controlled actual scope" } },
            reason = "closeout Normal HTTP producer"
        }, Guid.NewGuid().ToString(), '"' + defectVersion + '"');
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var package = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var page = await pm.GetFromJsonAsync<JsonElement>(root + "?limit=1");
        Assert.Equal(package, page.GetProperty("items")[0].GetProperty("id").GetGuid());
        var obligation = await db.RepairObligations.Where(x => x.DefectId == source.Defect).Select(x => x.Id).SingleAsync();
        var proposed = await Send(pm, root + $"/{package}/items", new
        { obligationId = obligation, mode = "NORMAL", repairPlan = "controlled Normal plan", checklistVersion = "v1", reason = "propose" },
            Guid.NewGuid().ToString(), created.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.Created, proposed.StatusCode);
        var item = (await proposed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var itemPath = root + $"/{package}/items/{item}";
        var detail = await supervisor.GetAsync(itemPath);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var key = Guid.NewGuid().ToString();
        var approval = await Send(supervisor, itemPath + "/approve", new { reason = "current Supervisor decision" }, key, detail.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.Created, approval.StatusCode);
        var replay = await Send(supervisor, itemPath + "/approve", new { reason = "current Supervisor decision" }, key, detail.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        var stale = await Send(supervisor, itemPath + "/approve", new { reason = "stale decision" }, Guid.NewGuid().ToString(), detail.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        var current = await pm.GetAsync(itemPath);
        var assigned = await Send(pm, itemPath + "/assign", new
        {
            task = new
            {
                defectId = source.Defect,
                defectVersion,
                sourceKind = "REPORTER",
                routeVersionId = source.Route,
                segmentSetId = source.Set,
                purpose = "POST_REPAIR",
                requiredMeasurementType = 1,
                measurementScope = "{}",
                assignedToUserId = source.Crew,
                dueAt = DateTimeOffset.UtcNow.AddDays(1)
            },
            reason = "actual Crew assignment"
        }, Guid.NewGuid().ToString(), current.Headers.ETag!.ToString());
        Assert.Equal(HttpStatusCode.Created, assigned.StatusCode);
        db.ChangeTracker.Clear();
        var binding = await db.Set<RepairFieldTaskBinding>().SingleAsync(x => x.ItemId == item);
        Assert.Equal("NORMAL", (await db.FieldInspectionTasks.SingleAsync(x => x.Id == binding.TaskId)).TaskMode);
        Assert.Equal(source.Crew, (await db.FieldInspectionAssignments.SingleAsync(x => x.Id == binding.AssignmentId)).AssignedToUserId);
        var listed = await pm.GetFromJsonAsync<JsonElement>(root + $"/{package}/items?mode=NORMAL");
        Assert.Equal(item, listed.GetProperty("items")[0].GetProperty("id").GetGuid());
        // Continue the SAME genuine Normal item through production HTTP/DI to durable final.
        var taskPath = $"/api/v1/projects/{source.Project}/field-inspection-tasks/{binding.TaskId}";
        await using (var dispatchScope = factory.Services.CreateAsyncScope())
        {
            var dispatch = new RoadGuardSystem.Services.Messaging.H6NotificationDispatchService(dispatchScope.ServiceProvider.GetRequiredService<RoadGuardSystem.Repositories.Messaging.IH6NotificationDispatchRepository>());
            for (var i = 0; i < 20; i++) { var outcome = await dispatch.ProcessOneAsync(); if (outcome.Status == "IDLE") break; }
        }
        var crewNoticeId = await db.Notifications.AsNoTracking().Where(x => x.RecipientUserId == source.Crew && x.SourceEntityType == "RepairWork" && x.SourceEntityId == item).Select(x => x.Id).SingleAsync();
        var navigation = await crew.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{crewNoticeId}/scope");
        Assert.Equal(binding.TaskId, navigation.GetProperty("taskId").GetGuid());
        Assert.Equal(source.Project, navigation.GetProperty("taskProjectId").GetGuid());
        Assert.Equal("repair.work.assigned.v1", navigation.GetProperty("eventCode").GetString());
        var crewList = await crew.GetFromJsonAsync<JsonElement>("/api/v1/me/inspection-tasks?mode=NORMAL");
        var crewSummary = Assert.Single(crewList.GetProperty("items").EnumerateArray());
        Assert.Equal(binding.TaskId, crewSummary.GetProperty("id").GetGuid());
        Assert.Equal("NORMAL", crewSummary.GetProperty("mode").GetString());
        var taskDetail = await crew.GetFromJsonAsync<JsonElement>(taskPath);
        Assert.Equal(taskDetail.GetProperty("mode").GetString(), crewSummary.GetProperty("mode").GetString());
        Assert.Equal(taskDetail.GetProperty("taskCode").GetString(), crewSummary.GetProperty("taskCode").GetString());
        var executionPath = itemPath + $"/tasks/{binding.TaskId}";
        Assert.Equal(HttpStatusCode.Created, (await Send(crew, taskPath + "/accept", new { reason = "accept genuine Normal task" },
            Guid.NewGuid().ToString(), await Version(crew, taskPath))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await Send(crew, taskPath + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow },
            Guid.NewGuid().ToString(), await Version(crew, taskPath))).StatusCode);
        var task = await crew.GetFromJsonAsync<JsonElement>(taskPath);
        var firstStart = task.GetProperty("firstStartOriginId").GetGuid();
        Guid executionStartId, executionFinishId;
        JsonElement? signedReceipt = null;
        if (signedOffline)
            (executionStartId, executionFinishId, signedReceipt) = await SignedExecution(crew, source.Project, item, binding.TaskId, binding.AssignmentId, firstStart, source.Crew);
        else
        {
            var assessment = await Send(crew, executionPath + "/assessment", new { originId = Guid.NewGuid(), fieldFirstStartId = firstStart },
                Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.True(assessment.StatusCode == HttpStatusCode.Created, await assessment.Content.ReadAsStringAsync());
            var assessmentId = (await assessment.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var execution = await Send(crew, executionPath + "/execution-start", new
            {
                originId = Guid.NewGuid(),
                fieldFirstStartId = firstStart,
                claimedAt = DateTimeOffset.UtcNow,
                assessmentId
            }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.True(execution.StatusCode == HttpStatusCode.Created, await execution.Content.ReadAsStringAsync());
            executionStartId = (await execution.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var finished = await Send(crew, executionPath + "/execution-finish", new
            {
                originId = Guid.NewGuid(),
                executionStartId,
                claimedAt = DateTimeOffset.UtcNow
            }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.True(finished.StatusCode == HttpStatusCode.Created, await finished.Content.ReadAsStringAsync());
            executionFinishId = (await finished.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        StoredFile after;
        if (signedOffline)
            after = await UploadAfter(crew, source.Project, binding.TaskId);
        else
        {
            // Controlled verified storage lineage only; this test does not assert real MinIO bytes.
            var now = DateTimeOffset.UtcNow;
            after = StoredFile.Create(Guid.NewGuid(), "private/normal-closeout/" + Guid.NewGuid(), "after.jpg", "image/jpeg", 4,
                new string('c', 64), source.Crew, now, null);
            var upload = UploadSession.Create(Guid.NewGuid(), after.Id, source.Crew, after.StorageUri, "AFTER", "image/jpeg", 4,
                after.Checksum, 8388608, now.AddHours(24));
            upload.StartUploading("fixture", now);
            db.AddRange(after, upload, FileScope.Create(Guid.NewGuid(), after.Id, source.Project, binding.TaskId, source.Crew, "AFTER", now));
            await db.SaveChangesAsync(); upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
            await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
        }
        var capturedAt = invalidAfter == "BEFORE_CLAIMED_FINISH"
            ? DateTimeOffset.UtcNow.AddDays(-1) : timeline?.GetUtcNow() ?? DateTimeOffset.UtcNow;
        var hasComparableGps = !signedOffline || anchored;
        var submission = await Send(crew, taskPath + "/submissions", new
        {
            originId = Guid.NewGuid(),
            startOriginId = firstStart,
            captureType = "REPAIR_CLAIM",
            repaired = true,
            measurements = new[] { new { sampleId = "depth", type = "DepressionDepth", value = 0, state = "KNOWN", dimension = "LENGTH",
                unit = "mm", locationReason = "on road", instrument = "depth gauge", method = "depth measurement" } },
            evidence = invalidAfter == "MISSING_AFTER" ? Array.Empty<object>() : new object[] { new { captureOriginId = Guid.NewGuid(), fileId = after.Id, purpose = "AFTER", checksumSha256 = after.Checksum,
                mediaType = after.MimeType, capturedAt, attemptChecklist = "POST_REPAIR_CAPTURE",
                coordinates = !hasComparableGps ? null : new { longitude = 105.0012, latitude = 0, accuracyMeters = 4, source = "GPS", acquiredAt = capturedAt } } },
            locationProof = new
            {
                kind = "POSITION_CHECKLIST",
                checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
                observedRouteVersionId = source.Route,
                observedChainageMeters = 0
            }
        }, Guid.NewGuid().ToString(), await Version(crew, taskPath));
        Assert.True(submission.StatusCode == HttpStatusCode.Created, await submission.Content.ReadAsStringAsync());
        var submissionBody = await submission.Content.ReadFromJsonAsync<JsonElement>();
        var submissionId = submissionBody.GetProperty("id").GetGuid();
        var sourceReadPath = itemPath + $"/source-tasks/{binding.TaskId}/submissions/";
        async Task<JsonElement> ReadSubmission(Guid readId)
        {
            using var direct = await pm.GetAsync(taskPath + "/submissions/" + readId);
            using var scoped = await pm.GetAsync(sourceReadPath + readId);
            Assert.Equal(HttpStatusCode.OK, direct.StatusCode); Assert.Equal(HttpStatusCode.OK, scoped.StatusCode);
            var a = await direct.Content.ReadAsStringAsync(); var b = await scoped.Content.ReadAsStringAsync();
            Assert.Equal(a, b);
            if (Environment.GetEnvironmentVariable("RG_SCOPE_HANDOFF_EVIDENCE") is { } directory)
            {
                Directory.CreateDirectory(directory);
                await File.WriteAllTextAsync(Path.Combine(directory, $"field-{readId}.json"), a);
            }
            return JsonDocument.Parse(a).RootElement.Clone();
        }
        var atIntake = await ReadSubmission(submissionId);
        var comparison = atIntake.GetProperty("locationComparison");
        Assert.Equal(100, comparison.GetProperty("thresholdMeters").GetDouble());
        Assert.Equal(hasComparableGps ? "OUTSIDE_THRESHOLD" : "NOT_COMPARABLE", comparison.GetProperty("status").GetString());
        if (hasComparableGps)
        {
            Assert.InRange(comparison.GetProperty("distanceMeters").GetDouble(), 132, 135);
            Assert.Equal("AFTER_EVIDENCE_GPS", comparison.GetProperty("source").GetString());
            Assert.Equal(signedOffline ? "SIGNED_CLAIMED_EXECUTION" : "VERIFIED_EXECUTION", comparison.GetProperty("timeBasis").GetString());
            await using var dispatchScope = factory.Services.CreateAsyncScope();
            var dispatch = new RoadGuardSystem.Services.Messaging.H6NotificationDispatchService(dispatchScope.ServiceProvider.GetRequiredService<RoadGuardSystem.Repositories.Messaging.IH6NotificationDispatchRepository>());
            for (var i = 0; i < 20; i++) { if ((await dispatch.ProcessOneAsync()).Status == "IDLE") break; }
            var alert = await db.Notifications.AsNoTracking().SingleAsync(x =>
                x.RecipientUserId == source.Pm && x.SourceEntityId == binding.TaskId && x.Body.Contains("GPS của ảnh sau sửa"));
            var alertScope = await pm.GetFromJsonAsync<JsonElement>($"/api/v1/notifications/{alert.Id}/scope");
            Assert.Equal(submissionId, alertScope.GetProperty("submissionId").GetGuid());
        }
        if (invalidAfter is null) Assert.Contains(atIntake.GetProperty("missingReasons").EnumerateArray(), x => x.GetString() == "AFTER_ATTEMPT_BINDING_UNAVAILABLE");
        Assert.False(atIntake.GetProperty("currentRepair").GetProperty("isEffectiveSubmission").GetBoolean());
        Assert.Equal(0, atIntake.GetProperty("locationProof").GetProperty("observedChainageMeters").GetDouble());

        var intake = await Send(crew, executionPath + "/attempts", new
        {
            fieldSubmissionId = submissionId,
            expectedContentHash = submissionBody.GetProperty("contentHash").GetString(),
            executionFinishId
        },
            Guid.NewGuid().ToString(), await Version(pm, itemPath));
        Assert.True(intake.StatusCode == HttpStatusCode.Created, await intake.Content.ReadAsStringAsync());
        using var initialRead = await crew.GetAsync(taskPath);
        Assert.True(initialRead.StatusCode == HttpStatusCode.OK, await initialRead.Content.ReadAsStringAsync() + logs.CombinedEntries);
        var initialContext = (await initialRead.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("repairContext");
        Assert.Equal(JsonValueKind.Null, initialContext.GetProperty("attempt").GetProperty("review").ValueKind);
        var attemptId = initialContext.GetProperty("attempt").GetProperty("attemptId").GetGuid();
        if (signedOffline)
        {
            var executionTime = initialContext.GetProperty("executionTime");
            using var wrongFtPolicy = await Send(pm, executionPath + "/attempts/reviews",
                new RepairAttemptReviewInput(submissionId, "ACCEPT", "NORMAL must not use a FastTrack result acceptance policy",
                    FastTrackOfflineAcceptance: new(FastTrackOfflineAcceptance.Policy, true, true, true, true)),
                Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.Equal(HttpStatusCode.Conflict, wrongFtPolicy.StatusCode);
            Assert.Equal("fast_track_offline_review_not_applicable", (await wrongFtPolicy.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            Assert.Equal("UNCERTAIN", executionTime.GetProperty("start").GetProperty("timeProvenance").GetString());
            Assert.Equal("UNCERTAIN", executionTime.GetProperty("finish").GetProperty("timeProvenance").GetString());
            Assert.Equal(JsonValueKind.Null, executionTime.GetProperty("finish").GetProperty("verifiedOriginalAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, executionTime.GetProperty("attempt").GetProperty("finishedAt").ValueKind);
            Assert.Equal("NO_SUPPORTED_PROOF_SOURCE", executionTime.GetProperty("reconciliationAvailability").GetString());
            Assert.Equal(new[] { "START_ORIGINAL_TIME_UNVERIFIED", "FINISH_ORIGINAL_TIME_UNVERIFIED", "ATTEMPT_TIME_UNVERIFIED" },
                executionTime.GetProperty("missingReasons").EnumerateArray().Select(x => x.GetString()));
            using var freshCrew = await Client(source.Crew);
            Assert.Equal(executionTime.GetRawText(), (await freshCrew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext").GetProperty("executionTime").GetRawText());
            Assert.Equal(executionTime.GetRawText(), (await pm.GetFromJsonAsync<JsonElement>(itemPath)).GetProperty("executionTime").GetRawText());
            using var pmWeb = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(x => x.Id == source.Pm)).Email!);
            using var offlineAccept = await Send(pmWeb, executionPath + "/attempts/reviews", new { fieldSubmissionId = submissionId, decision = "ACCEPT", reason = "must not turn signed time into proof" }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.Equal(HttpStatusCode.Conflict, offlineAccept.StatusCode);
            Assert.Equal("repair_review_source_insufficient", (await offlineAccept.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
            using var fakeFinish = await Send(crew, executionPath + "/execution-finish", new { originId = Guid.NewGuid(), executionStartId, claimedAt = DateTimeOffset.UtcNow }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.Equal(HttpStatusCode.Conflict, fakeFinish.StatusCode);
            Assert.Single(await db.Set<RepairExecutionFinish>().Where(x => x.ItemId == item).ToArrayAsync());
            Assert.Single(await db.Set<RepairAttempt>().Where(x => x.ItemId == item).ToArrayAsync());
            Assert.Empty(await db.Set<OfflineOriginTimeVerification>().Where(x => x.ProjectId == source.Project).ToArrayAsync());
            Assert.Empty(await db.Set<DeadlineClock>().Where(x => x.TargetId == item && x.Kind == DeadlineClockKind.FinishedDataSync).ToArrayAsync());
            var physical = await db.Set<RepairAttempt>().AsNoTracking().SingleAsync(x => x.Id == attemptId);
            Assert.Null(physical.StartedAt); Assert.Null(physical.FinishedAt); Assert.Equal(RepairTimeProvenance.Uncertain, physical.TimeProvenance);
            if (invalidAfter is not null)
            {
                using var rejectedEvidence = await Send(pmWeb, executionPath + "/attempts/reviews", new RepairAttemptReviewInput(submissionId, "ACCEPT", "Reviewed declared offline result but incomplete evidence must still be rejected", new(NormalOfflineAcceptance.Policy, true, true, true)), Guid.NewGuid().ToString(), await Version(pm, itemPath));
                Assert.Equal(HttpStatusCode.Conflict, rejectedEvidence.StatusCode);
                Assert.Empty(await db.Set<RepairAttemptReview>().Where(x => x.ItemId == item && x.Decision == "ACCEPT").ToArrayAsync());
                Assert.Equal(RepairItemState.Submitted, (await db.RepairItems.AsNoTracking().SingleAsync(x => x.Id == item)).State);
                return;
            }
            Assert.Equal("VERIFIED", (await crew.GetFromJsonAsync<JsonElement>($"/api/v1/files/{after.Id}")).GetProperty("status").GetString());
            if (Environment.GetEnvironmentVariable("RG_NORMAL_OFFLINE_EVIDENCE") is { } output)
                await File.WriteAllTextAsync(output, JsonSerializer.Serialize(new { projectId = source.Project, packageId = package, itemId = item, taskId = binding.TaskId, bindingId = binding.Id, binding.AssignmentId, originalActorId = source.Crew, actualImporterId = handover ? source.Pm : source.Crew, submissionId, attemptId, fileId = after.Id, signedReceipt, executionTime, acceptStatus = (int)offlineAccept.StatusCode }));
            var offlineConfirmation = new NormalOfflineAcceptance(NormalOfflineAcceptance.Policy, true, true, true);
            var acceptBody = new RepairAttemptReviewInput(submissionId, "ACCEPT", "Đã kiểm hồ sơ và xác nhận chứng cứ sau sửa; giờ gốc chưa xác minh", offlineConfirmation);
            Assert.True(executionTime.GetProperty("normalOfflineReview").GetProperty("eligible").GetBoolean(), executionTime.GetRawText());
            Assert.Equal(anchored ? expectedTiming : "METADATA_MISSING",
                executionTime.GetProperty("start").GetProperty("timeAssessment").GetProperty("status").GetString());
            Assert.Equal(anchored ? expectedTiming : "METADATA_MISSING",
                executionTime.GetProperty("finish").GetProperty("timeAssessment").GetProperty("status").GetString());
            // Retained signed history cannot be rewritten even inside the isolated SQL database.
            var retainedStart = db.Set<OfflineOperationBinding>().Where(x => x.EffectId == executionStartId && x.ProjectId == source.Project);
            var tamper = await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() =>
                retainedStart.ExecuteUpdateAsync(u => u.SetProperty(x => x.CorePayloadHash, new string('0', 64))));
            Assert.Contains("Offline source history is append-only", tamper.Message, StringComparison.Ordinal);
            Assert.Equal((await db.Set<RepairExecutionStart>().AsNoTracking().SingleAsync(x => x.Id == executionStartId)).ContentHash,
                (await retainedStart.AsNoTracking().SingleAsync()).CorePayloadHash);
            foreach (var bad in new[] { acceptBody with { Reason = "ok" }, acceptBody with { NormalOfflineAcceptance = offlineConfirmation with { EvidenceReviewed = false } },
                acceptBody with { NormalOfflineAcceptance = offlineConfirmation with { OriginalTimeUnverifiedAcknowledged = false } },
                acceptBody with { NormalOfflineAcceptance = offlineConfirmation with { AfterEvidenceConfirmed = false } },
                acceptBody with { Decision = "SUPPLEMENT" }, acceptBody with { NormalOfflineAcceptance = offlineConfirmation with { Basis = "force" } } })
            {
                using var invalid = await Send(pmWeb, executionPath + "/attempts/reviews", bad, Guid.NewGuid().ToString(), await Version(pm, itemPath));
                Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
            }
            foreach (var wrongReviewActor in new[] { crew, supervisor })
            {
                using var denied = await Send(wrongReviewActor, executionPath + "/attempts/reviews", acceptBody, Guid.NewGuid().ToString(), await Version(pm, itemPath));
                Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            }
            pmWeb.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using (var csrfDenied = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, Guid.NewGuid().ToString(), await Version(pm, itemPath)))
                Assert.Equal(HttpStatusCode.Forbidden, csrfDenied.StatusCode);
            await WebCookieTestClient.RefreshCsrf(pmWeb);
            using (var offlineStale = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, Guid.NewGuid().ToString(), "\"AAAAAAAAAAA=\""))
                Assert.Equal(HttpStatusCode.Conflict, offlineStale.StatusCode);
            var priorSubmissionId = submissionId;
            const string reworkReason = "Kiểm tra lại vị trí sửa trước khi nộp hồ sơ";
            using var supplementReview = await Send(pmWeb, executionPath + "/attempts/reviews", new RepairAttemptReviewInput(submissionId, "SUPPLEMENT", reworkReason), Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.Equal(HttpStatusCode.Created, supplementReview.StatusCode);
            var crewRework = (await freshCrew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext").GetProperty("attempt").GetProperty("review");
            Assert.Equal(reworkReason, crewRework.GetProperty("reason").GetString());
            var originalPayload = await db.Set<RoadGuardSystem.BusinessObjects.Inspections.FieldInspectionSubmission>().AsNoTracking().SingleAsync(x => x.Id == submissionId);
            var supplementPayload = System.Text.Json.Nodes.JsonNode.Parse(originalPayload.PayloadJson)!.AsObject();
            supplementPayload["originId"] = Guid.NewGuid(); supplementPayload["parentSubmissionId"] = submissionId;
            using var supplementResponse = await Send(crew, taskPath + "/submissions", supplementPayload, Guid.NewGuid().ToString(), await Version(crew, taskPath));
            Assert.True(supplementResponse.StatusCode == HttpStatusCode.Created, await supplementResponse.Content.ReadAsStringAsync());
            var supplementData = await supplementResponse.Content.ReadFromJsonAsync<JsonElement>(); submissionId = supplementData.GetProperty("id").GetGuid();
            using var supplementIntake = await Send(crew, executionPath + "/attempts/supplements", new { fieldSubmissionId = submissionId, expectedContentHash = supplementData.GetProperty("contentHash").GetString() }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.True(supplementIntake.StatusCode == HttpStatusCode.Created, await supplementIntake.Content.ReadAsStringAsync());
            var afterSupplement = (await crew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext");
            Assert.Equal(JsonValueKind.Null, afterSupplement.GetProperty("attempt").GetProperty("review").ValueKind);
            Assert.Equal(attemptId, afterSupplement.GetProperty("attempt").GetProperty("attemptId").GetGuid());
            using (var staleSubmission = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, Guid.NewGuid().ToString(), await Version(pm, itemPath)))
                Assert.Equal(HttpStatusCode.Conflict, staleSubmission.StatusCode);
            acceptBody = acceptBody with { FieldSubmissionId = submissionId };
            var reviewKey = Guid.NewGuid().ToString(); var reviewVersion = await Version(pm, itemPath);
            var acceptRacers = await Task.WhenAll(Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, reviewKey, reviewVersion),
                Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, reviewKey, reviewVersion));
            Assert.Equal(new[] { 200, 201 }, acceptRacers.Select(x => (int)x.StatusCode).Order());
            var reviewBody = await acceptRacers[0].Content.ReadAsStringAsync();
            Assert.Equal(reviewBody, await acceptRacers[1].Content.ReadAsStringAsync());
            foreach (var response in acceptRacers) response.Dispose();
            using var reviewReplay = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, reviewKey, reviewVersion);
            Assert.Equal(HttpStatusCode.OK, reviewReplay.StatusCode); Assert.Equal(reviewBody, await reviewReplay.Content.ReadAsStringAsync());
            using var keyConflict = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody with { Reason = "Different intentional review reason" }, reviewKey, reviewVersion);
            Assert.Equal(HttpStatusCode.Conflict, keyConflict.StatusCode);
            var readAccepted = (await freshCrew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext").GetProperty("executionTime");
            var currentDecision = readAccepted.GetProperty("normalOfflineReview").GetProperty("currentDecision");
            Assert.Equal(NormalOfflineAcceptance.Policy, currentDecision.GetProperty("basis").GetString());
            Assert.False(currentDecision.GetProperty("originalTimeVerified").GetBoolean());
            Assert.Equal(handover ? source.Pm : source.Crew, currentDecision.GetProperty("finishImporterId").GetGuid());
            Assert.Equal(source.Crew, currentDecision.GetProperty("originalCrewId").GetGuid());
            Assert.Equal(submissionId, currentDecision.GetProperty("submissionId").GetGuid());
            Assert.Equal(attemptId, currentDecision.GetProperty("attemptId").GetGuid());
            Assert.Equal(source.Pm, currentDecision.GetProperty("actorId").GetGuid());
            Assert.Equal("UNCERTAIN", readAccepted.GetProperty("attempt").GetProperty("timeProvenance").GetString());
            Assert.Equal(JsonValueKind.Null, readAccepted.GetProperty("attempt").GetProperty("finishedAt").ValueKind);
            var reviewHistory = await pm.GetFromJsonAsync<JsonElement>(itemPath + "/history");
            Assert.Equal(NormalOfflineAcceptance.Policy, reviewHistory.GetProperty("attemptReviews").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == currentDecision.GetProperty("reviewId").GetGuid()).GetProperty("normalOfflineAcceptance").GetProperty("basis").GetString());
            var beforeFinal = await db.RepairObligations.AsNoTracking().SingleAsync(x => x.Id == binding.ObligationId);
            Assert.False(beforeFinal.IsResolved);
            using var finalOffline = await Send(supervisor, itemPath + "/final-confirmation", new { reason = "Xác nhận cuối kết quả NORMAL theo hồ sơ Offline và quyết định PM" }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
            Assert.True(finalOffline.StatusCode == HttpStatusCode.Created, await finalOffline.Content.ReadAsStringAsync());
            Assert.True((await db.RepairObligations.AsNoTracking().SingleAsync(x => x.Id == binding.ObligationId)).IsResolved);
            Assert.Equal("Confirmed", (await pm.GetFromJsonAsync<JsonElement>(itemPath)).GetProperty("state").GetString());
            Assert.Null((await db.Set<RepairExecutionFinish>().AsNoTracking().SingleAsync(x => x.Id == executionFinishId)).VerifiedOriginalAt);
            var immutableAttempt = await db.Set<RepairAttempt>().AsNoTracking().SingleAsync(x => x.Id == attemptId);
            Assert.Null(immutableAttempt.StartedAt); Assert.Null(immutableAttempt.FinishedAt); Assert.Equal(RepairTimeProvenance.Uncertain, immutableAttempt.TimeProvenance);
            Assert.Empty(await db.Set<DeadlineClock>().Where(x => x.TargetId == item && x.Kind == DeadlineClockKind.FinishedDataSync).ToArrayAsync());
            Assert.Single(await db.Set<RepairAttemptReview>().Where(x => x.ItemId == item && x.Decision == "ACCEPT").ToArrayAsync());
            if (Environment.GetEnvironmentVariable("RG_NORMAL_OFFLINE_ACCEPT_EVIDENCE") is { } acceptanceOutput)
                await File.WriteAllTextAsync(acceptanceOutput + (handover ? ".handover.json" : ".direct.json"), JsonSerializer.Serialize(new { projectId = source.Project, packageId = package, itemId = item, taskId = binding.TaskId, submissionId, attemptId, request = acceptBody, response = JsonDocument.Parse(reviewBody).RootElement, executionTime = readAccepted, finalStatus = (int)finalOffline.StatusCode }));
            var offlineExports = $"/api/v1/projects/{source.Project}/exports";
            using var exportResponse = await Send(pm, offlineExports, new { kind = "DOSSIER", format = "PDF", repairItemIds = new[] { item } }, Guid.NewGuid().ToString());
            Assert.True(exportResponse.StatusCode == HttpStatusCode.Accepted, await exportResponse.Content.ReadAsStringAsync());
            var exportId = (await exportResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            var capturedExport = await db.Set<RoadGuardSystem.BusinessObjects.Exports.ExportJob>().AsNoTracking().SingleAsync(x => x.Id == exportId);
            var capturedSnapshot = await db.Set<RoadGuardSystem.BusinessObjects.Exports.ExportSnapshot>().AsNoTracking().SingleAsync(x => x.Id == capturedExport.SnapshotId);
            Assert.Contains(NormalOfflineAcceptance.Policy, capturedSnapshot.PayloadJson);
            Assert.Contains("UNCERTAIN", capturedSnapshot.PayloadJson);
            Assert.Contains("\"originalTimeVerified\":false", capturedSnapshot.PayloadJson);
            using var exportedManifest = await pm.GetAsync(offlineExports + $"/{exportId}/manifest");
            Assert.Equal(HttpStatusCode.OK, exportedManifest.StatusCode);
            var exportManifestText = await exportedManifest.Content.ReadAsStringAsync();
            await using (var exportScope = factory.Services.CreateAsyncScope())
                Assert.True(await exportScope.ServiceProvider.GetRequiredService<IExportService>().ProcessNextAsync(default));
            using var pdf = await pm.GetAsync(offlineExports + $"/{exportId}/content");
            Assert.True(pdf.StatusCode == HttpStatusCode.OK, await pdf.Content.ReadAsStringAsync()); var offlinePdf = await pdf.Content.ReadAsByteArrayAsync(); Assert.True(offlinePdf.AsSpan().StartsWith("%PDF-"u8));
            var storedReview = await db.Set<RepairAttemptReview>().AsNoTracking().SingleAsync(x => x.ItemId == item && x.Decision == "ACCEPT");
            Assert.Contains(NormalOfflineAcceptance.Policy, storedReview.AssessmentFactsJson);
            Assert.Contains(after.Id.ToString(), storedReview.AssessmentFactsJson);
            var finalItem = await pm.GetFromJsonAsync<JsonElement>(itemPath);
            using var reopenedOffline = await Send(supervisor, itemPath + "/corrections", new { supersedesDecisionId = finalItem.GetProperty("effectiveDecisionId").GetGuid(), result = "UNREPAIRED", reason = "Reopen isolated NORMAL Offline acceptance for correction regression", basis = new { text = "Recheck result without rewriting original uncertain execution times", evidenceReferenceIds = Array.Empty<Guid>() } }, Guid.NewGuid().ToString(), await Version(supervisor, itemPath));
            Assert.True(reopenedOffline.StatusCode == HttpStatusCode.Created, await reopenedOffline.Content.ReadAsStringAsync());
            Assert.False((await db.RepairObligations.AsNoTracking().SingleAsync(x => x.Id == binding.ObligationId)).IsResolved);
            var correctedHistory = await pm.GetFromJsonAsync<JsonElement>(itemPath + "/history");
            Assert.Equal(NormalOfflineAcceptance.Policy, correctedHistory.GetProperty("attemptReviews").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == currentDecision.GetProperty("reviewId").GetGuid()).GetProperty("normalOfflineAcceptance").GetProperty("basis").GetString());
            using var oldExport = await pm.GetAsync(offlineExports + $"/{exportId}/content"); Assert.Equal(offlinePdf, await oldExport.Content.ReadAsByteArrayAsync());
            Assert.Equal(exportManifestText, await pm.GetStringAsync(offlineExports + $"/{exportId}/manifest"));
            await db.ProjectMembers.Where(x => x.ProjectId == source.Project && x.UserId == source.Pm).ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
            using (var deniedReplay = await Send(pmWeb, executionPath + "/attempts/reviews", acceptBody, reviewKey, reviewVersion)) Assert.Equal(HttpStatusCode.Forbidden, deniedReplay.StatusCode);
            await db.ProjectMembers.Where(x => x.ProjectId == source.Project && x.UserId == source.Pm).ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Active));
            var outsider = await sql.CreateUserAsync("offline-other-crew-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.RepairCrew);
            using var offlineOtherCrew = await Client(outsider.Id);
            using var wrongActor = await offlineOtherCrew.GetAsync(taskPath);
            Assert.Contains(wrongActor.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
            using var wrongProject = await crew.GetAsync(taskPath.Replace(source.Project.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal));
            Assert.Contains(wrongProject.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
            var assignmentRow = await db.FieldInspectionAssignments.SingleAsync(x => x.Id == binding.AssignmentId);
            assignmentRow.End(DateTimeOffset.UtcNow.AddSeconds(1), "isolated revocation check"); await db.SaveChangesAsync();
            using var revoked = await freshCrew.GetAsync(taskPath);
            if (revoked.StatusCode == HttpStatusCode.OK)
                Assert.Equal(JsonValueKind.Null, (await revoked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("repairContext").ValueKind);
            else Assert.Contains(revoked.StatusCode, new[] { HttpStatusCode.Forbidden, HttpStatusCode.NotFound });
            return;
        }
        async Task RequestSupplement(string reason)
        {
            var key = Guid.NewGuid().ToString(); var version = await Version(pm, itemPath);
            var body = new { fieldSubmissionId = submissionId, decision = "SUPPLEMENT", reason };
            using var review = await Send(pm, executionPath + "/attempts/reviews", body, key, version);
            Assert.True(review.StatusCode == HttpStatusCode.Created, await review.Content.ReadAsStringAsync());
            var reviewId = (await review.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("reviewId").GetGuid();
            using var newCrewSession = await Client(source.Crew);
            foreach (var session in new[] { crew, newCrewSession })
            {
                var current = (await session.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext").GetProperty("attempt");
                Assert.Equal(attemptId, current.GetProperty("attemptId").GetGuid());
                Assert.Equal(submissionId, current.GetProperty("effectiveSubmissionId").GetGuid());
                var actual = current.GetProperty("review");
                Assert.Equal(reviewId, actual.GetProperty("reviewId").GetGuid());
                Assert.Equal("SUPPLEMENT", actual.GetProperty("decision").GetString());
                Assert.Equal(reason, actual.GetProperty("reason").GetString());
            }
            await using var persisted = sql.CreateDbContext();
            var stored = await persisted.Set<RepairAttemptReview>().SingleAsync(x => x.Id == reviewId);
            Assert.Equal(submissionId, stored.SubmissionId); Assert.Equal(attemptId, stored.AttemptId); Assert.Equal(reason, stored.Reason);
            using var historyResponse = await pm.GetAsync(itemPath + "/history");
            Assert.True(historyResponse.StatusCode == HttpStatusCode.OK, await historyResponse.Content.ReadAsStringAsync() + logs.CombinedEntries);
            var history = await historyResponse.Content.ReadFromJsonAsync<JsonElement>();
            var historicReview = history.GetProperty("attemptReviews").EnumerateArray().Single(row => row.GetProperty("id").GetGuid() == reviewId);
            Assert.Equal(submissionId, historicReview.GetProperty("submissionId").GetGuid());
            Assert.Equal(attemptId, historicReview.GetProperty("attemptId").GetGuid());
            Assert.Equal(reason, historicReview.GetProperty("reason").GetString());
            Assert.True(historicReview.GetProperty("current").GetBoolean());
        }
        using var successor = await Send(pm, itemPath + "/normal-successors",
            new RepairNormalContinuationInput("Thi công tại vị trí đã giao", "v1", "Đã thi công ở vị trí khác", null),
            Guid.NewGuid().ToString(), await Version(pm, itemPath));
        Assert.Equal(HttpStatusCode.Conflict, successor.StatusCode);
        Assert.Equal("submitted_or_finished_history_requires_intake_review",
            (await successor.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await RequestSupplement("Kiểm tra lại tọa độ ảnh của lần sửa hiện tại");
        var supplementReviewRead = await ReadSubmission(submissionId);
        Assert.Equal("SUPPLEMENT", supplementReviewRead.GetProperty("currentRepair").GetProperty("reviewDecision").GetString());

        var otherCrew = await sql.CreateUserAsync("reason-other-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.RepairCrew);
        using var unauthorizedCrew = await Client(otherCrew.Id);
        Assert.Equal(HttpStatusCode.Forbidden, (await unauthorizedCrew.GetAsync(taskPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await crew.GetAsync(taskPath.Replace(source.Project.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal))).StatusCode);
        using var revised = await Send(crew, taskPath + "/submissions", new
        {
            originId = Guid.NewGuid(),
            startOriginId = firstStart,
            parentSubmissionId = submissionId,
            captureType = "REPAIR_CLAIM",
            repaired = true,
            measurements = Array.Empty<object>(),
            evidence = Array.Empty<object>()
        }, Guid.NewGuid().ToString(), await Version(crew, taskPath));
        Assert.True(revised.StatusCode == HttpStatusCode.Created, await revised.Content.ReadAsStringAsync());
        var revisedBody = await revised.Content.ReadFromJsonAsync<JsonElement>();
        var revisedId = revisedBody.GetProperty("id").GetGuid();
        Assert.Equal(JsonValueKind.Null, (await ReadSubmission(revisedId)).GetProperty("locationProof").ValueKind);
        using var linkedSupplement = await Send(crew, executionPath + "/attempts/supplements", new
        { fieldSubmissionId = revisedId, expectedContentHash = revisedBody.GetProperty("contentHash").GetString() },
            Guid.NewGuid().ToString(), await Version(pm, itemPath));
        Assert.True(linkedSupplement.StatusCode == HttpStatusCode.Created, await linkedSupplement.Content.ReadAsStringAsync());
        var updatedAttempt = (await crew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext").GetProperty("attempt");
        Assert.Equal(attemptId, updatedAttempt.GetProperty("attemptId").GetGuid());
        Assert.Equal(revisedId, updatedAttempt.GetProperty("effectiveSubmissionId").GetGuid());
        Assert.Equal(JsonValueKind.Null, updatedAttempt.GetProperty("review").ValueKind);
        var supplementedRead = await ReadSubmission(submissionId);
        Assert.Equal(JsonValueKind.Null, supplementedRead.GetProperty("currentRepair").GetProperty("reviewId").ValueKind);
        var afterSupplementHistory = await pm.GetFromJsonAsync<JsonElement>(itemPath + "/history");
        Assert.All(afterSupplementHistory.GetProperty("attemptReviews").EnumerateArray(), row => Assert.False(row.GetProperty("current").GetBoolean()));
        var effectiveIntake = Assert.Single(afterSupplementHistory.GetProperty("intakeSubmissions").EnumerateArray().Where(row => row.GetProperty("effective").GetBoolean()));
        Assert.Equal(revisedId, effectiveIntake.GetProperty("submissionId").GetGuid());
        Assert.Equal(attemptId, effectiveIntake.GetProperty("attemptId").GetGuid());
        submissionId = revisedId;
        await RequestSupplement("Kiểm tra lại ảnh bổ sung của bản mới");
        // A second supplement must clear the review again before ACCEPT can target the new intake.
        using var finalRevision = await Send(crew, taskPath + "/submissions", new
        {
            originId = Guid.NewGuid(),
            startOriginId = firstStart,
            parentSubmissionId = submissionId,
            captureType = "REPAIR_CLAIM",
            repaired = true,
            measurements = new[] { new { sampleId = "depth", type = "DepressionDepth", value = 0, state = "KNOWN", dimension = "LENGTH",
                unit = "mm", locationReason = "on road", instrument = "depth gauge", method = "depth measurement" } },
            evidence = new[] { new { captureOriginId = Guid.NewGuid(), fileId = after.Id, purpose = "AFTER", checksumSha256 = after.Checksum,
                mediaType = after.MimeType, capturedAt = DateTimeOffset.UtcNow, attemptChecklist = "POST_REPAIR_CAPTURE" } },
            locationProof = new
            {
                kind = "POSITION_CHECKLIST",
                checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
                observedRouteVersionId = source.Route,
                observedChainageMeters = 1
            }
        }, Guid.NewGuid().ToString(), await Version(crew, taskPath));
        Assert.True(finalRevision.StatusCode == HttpStatusCode.Created, await finalRevision.Content.ReadAsStringAsync());
        var finalRevisionBody = await finalRevision.Content.ReadFromJsonAsync<JsonElement>();
        submissionId = finalRevisionBody.GetProperty("id").GetGuid();
        using var finalLink = await Send(crew, executionPath + "/attempts/supplements", new
        { fieldSubmissionId = submissionId, expectedContentHash = finalRevisionBody.GetProperty("contentHash").GetString() },
            Guid.NewGuid().ToString(), await Version(pm, itemPath));
        Assert.True(finalLink.StatusCode == HttpStatusCode.Created, await finalLink.Content.ReadAsStringAsync());
        var reviewed = await Send(pm, executionPath + "/attempts/reviews", new
        {
            fieldSubmissionId = submissionId,
            decision = "ACCEPT",
            reason = "source-backed genuine Normal review"
        }, Guid.NewGuid().ToString(), await Version(pm, itemPath));
        Assert.True(reviewed.StatusCode == HttpStatusCode.Created, await reviewed.Content.ReadAsStringAsync());
        var afterReview = (await crew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext");
        Assert.Equal("ACCEPT", afterReview.GetProperty("attempt").GetProperty("review").GetProperty("decision").GetString());
        Assert.Equal(JsonValueKind.Null, afterReview.GetProperty("attempt").GetProperty("review").GetProperty("reason").ValueKind);
        Assert.Equal(JsonValueKind.Null, afterReview.GetProperty("finalDecision").ValueKind);
        var acceptedRead = await ReadSubmission(submissionId);
        Assert.Equal("ACCEPT", acceptedRead.GetProperty("currentRepair").GetProperty("reviewDecision").GetString());
        Assert.Equal(JsonValueKind.Null, acceptedRead.GetProperty("currentRepair").GetProperty("finalDecisionId").ValueKind);
        Assert.Equal(atIntake.GetProperty("missingReasons").GetRawText(), acceptedRead.GetProperty("missingReasons").GetRawText());
        var candidateRoot = $"/api/v1/projects/{source.Project}";
        var candidatePath = candidateRoot + "/candidate-decisions";
        await using var candidateDb = sql.CreateDbContext();
        var candidateProject = await candidateDb.Projects.SingleAsync(x => x.Id == source.Project);
        candidateProject.EngineeringUtmSrid = 32648;
        await candidateDb.SaveChangesAsync();
        var pmName = await candidateDb.Users.Where(x => x.Id == source.Pm).Select(x => x.UserName).SingleAsync();
        var supervisorName = await candidateDb.Users.Where(x => x.Id == source.Supervisor).Select(x => x.UserName).SingleAsync();
        using var geometryClient = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var candidateGeometry = await Huy01ReporterReportsApiTests.CreatePublishedGeometryAsync(
            geometryClient, pmName!, supervisorName!, source.Project);
        var originalReportId = await candidateDb.Set<HuyDefectSourceLink>().Where(x => x.DefectId == source.Defect)
            .Select(x => x.ReportSourceId).SingleAsync();
        var original = await candidateDb.Reports.SingleAsync(x => x.Id == originalReportId);
        var photo = Assert.Single(original.OriginalEvidence);

        async Task<CandidateDecisionRequestDto> ReportLinkRequest(string description)
        {
            var now = DateTimeOffset.UtcNow;
            var report = Report.Create(Guid.NewGuid(), original.ReporterUserId, description, now,
                [VerifiedEvidenceReference.Create(Guid.NewGuid(), photo.FileId, photo.FileVersion, photo.OwnerUserId)]);
            var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
            incident.Triage(source.Project, CaseVerificationMethod.ExistingEvidence, "Retained report evidence", now);
            candidateDb.AddRange(report, incident, new HuyCaseReportLink
            {
                Id = Guid.NewGuid(),
                CaseId = incident.Id,
                ReportId = report.Id,
                StartedAt = now
            });
            candidateDb.Entry(incident).Property<Guid?>("GeometryRouteVersionId").CurrentValue = candidateGeometry.Route;
            candidateDb.Entry(incident).Property<Guid?>("GeometrySegmentSetId").CurrentValue = candidateGeometry.Set;
            await candidateDb.SaveChangesAsync();
            var page = await pm.GetFromJsonAsync<CandidateMatchPageDto>(
                candidateRoot + $"/candidates?sourceKind=REPORT&sourceId={report.Id}&expand=true");
            var target = Assert.Single(page!.Items, row => row.DefectId == source.Defect);
            return new("REPORT", report.Id, page.Source.Version, page.GeometryVersion, "LINK_EXISTING",
                target.DefectId, target.Version, null, description, null, null);
        }

        var activeRepairLink = await ReportLinkRequest("Report during active repair");
        var activeRepairKey = Guid.NewGuid().ToString();
        using var activeLinked = await Send(pm, candidatePath, activeRepairLink, activeRepairKey);
        Assert.True(activeLinked.StatusCode == HttpStatusCode.Created, await activeLinked.Content.ReadAsStringAsync());

        var finalKey = Guid.NewGuid().ToString(); var finalVersion = await Version(pm, itemPath);
        Assert.Equal(HttpStatusCode.Forbidden, (await Send(pm, itemPath + "/final-confirmation", new { reason = "wrong role" },
            Guid.NewGuid().ToString(), finalVersion)).StatusCode);
        var final = await Send(supervisor, itemPath + "/final-confirmation", new { reason = "verified Normal final" }, finalKey, finalVersion);
        Assert.True(final.StatusCode == HttpStatusCode.Created, await final.Content.ReadAsStringAsync());
        var confirmedRead = await ReadSubmission(submissionId);
        Assert.Equal("CONFIRMED", confirmedRead.GetProperty("currentRepair").GetProperty("finalDecisionResult").GetString());
        Assert.Empty(confirmedRead.GetProperty("currentRepair").GetProperty("missingReasons").EnumerateArray());
        Assert.Equal(atIntake.GetProperty("missingReasons").GetRawText(), confirmedRead.GetProperty("missingReasons").GetRawText());

        var completedScopeRead = await pm.GetFromJsonAsync<JsonElement>(root + $"/eligibility?defectId={source.Defect}&scope.physicalRoadId={source.Road}&scope.routeVersionId={source.Route}&scope.segmentSetId={source.Set}&scope.fromMeters=1&scope.toMeters=2&scope.offsetFromMeters=0&scope.offsetToMeters=1");
        Assert.False(completedScopeRead.GetProperty("eligible").GetBoolean());
        Assert.Equal("completed_scope_conflict", completedScopeRead.GetProperty("code").GetString());
        var duplicateScope = new { physicalRoadId = source.Road, routeVersionId = source.Route, segmentSetId = source.Set, fromMeters = 1m, toMeters = 2m, offsetFromMeters = 0m, offsetToMeters = 1m };
        var defectEtag = '"' + Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync()) + '"';
        using var completedDuplicate = await Send(pm, root, new { defectId = source.Defect, defectVersion = defectEtag.Trim('"'), obligations = new[] { new { kind = "FORMAL_REPAIR", mandatory = true, scope = duplicateScope, reason = "must not reserve completed scope again" } }, reason = "completed duplicate" }, Guid.NewGuid().ToString(), defectEtag);
        Assert.Equal(HttpStatusCode.Conflict, completedDuplicate.StatusCode);
        Assert.Equal("completed_scope_conflict", (await completedDuplicate.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        using var replayedLink = await Send(pm, candidatePath, activeRepairLink, activeRepairKey);
        Assert.Equal(HttpStatusCode.Created, replayedLink.StatusCode);
        Assert.Equal(activeLinked.Headers.Location, replayedLink.Headers.Location);
        Assert.Equal(await activeLinked.Content.ReadAsStringAsync(), await replayedLink.Content.ReadAsStringAsync());
        var recurrence = await ReportLinkRequest("Possible recurrence after repair");
        using var staleTarget = await Send(pm, candidatePath,
            recurrence with { TargetVersion = Convert.ToBase64String(new byte[8]) }, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, staleTarget.StatusCode);
        using var blocked = await Send(pm, candidatePath, recurrence, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("repaired_defect_requires_recurrence_review",
            (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.False(await candidateDb.SourceDecisions.AnyAsync(x => EF.Property<Guid?>(x, "ReportSourceId") == recurrence.SourceId));
        Assert.False(await candidateDb.Set<HuyDefectSourceLink>().AnyAsync(x => x.ReportSourceId == recurrence.SourceId));

        Assert.Equal(HttpStatusCode.OK, (await Send(supervisor, itemPath + "/final-confirmation", new { reason = "verified Normal final" }, finalKey, finalVersion)).StatusCode);
        await using (var persisted = sql.CreateDbContext())
        {
            var resolved = await persisted.RepairItems.SingleAsync(x => x.Id == item);
            Assert.Equal(RepairItemState.Confirmed, resolved.State);
            Assert.True((await persisted.RepairObligations.SingleAsync(x => x.Id == resolved.ObligationId)).IsResolved);
            Assert.True((await persisted.RepairPackages.Include(x => x.Obligations).SingleAsync(x => x.Id == package)).IsComplete);
            Assert.NotNull((await persisted.Set<DeadlineClock>().SingleAsync(x => x.TargetId == item && x.Kind == DeadlineClockKind.SupervisorFinalConfirmation)).CompletedAt);
        }
        var afterFinal = (await crew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext");
        Assert.Equal("CONFIRMED", afterFinal.GetProperty("finalDecision").GetProperty("result").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await crew.GetAsync(root)).StatusCode);
        var exports = $"/api/v1/projects/{source.Project}/exports";
        var archived = await CaptureDossier(new { kind = "DOSSIER", format = "PDF", repairItemIds = new[] { item } });
        var originalManifest = await ReadManifest(archived);
        Assert.Equal("AVAILABLE", Acceptance(originalManifest));
        var originalPdf = useMinio ? await RenderAndRead(archived) : null;
        var finalDecision = (await (await pm.GetAsync(itemPath)).Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("effectiveDecisionId").GetGuid();
        var correction = await Send(supervisor, itemPath + "/corrections", new
        {
            supersedesDecisionId = finalDecision,
            result = "UNREPAIRED",
            reason = "Reopen after site review",
            basis = new { text = "Physical finish no longer meets acceptance criteria", evidenceReferenceIds = Array.Empty<Guid>() }
        }, Guid.NewGuid().ToString(), await Version(supervisor, itemPath));
        Assert.True(correction.StatusCode == HttpStatusCode.Created, await correction.Content.ReadAsStringAsync());
        var afterCorrection = (await crew.GetFromJsonAsync<JsonElement>(taskPath)).GetProperty("repairContext");
        Assert.Equal("UNREPAIRED", afterCorrection.GetProperty("finalDecision").GetProperty("result").GetString());
        var correctedRead = await ReadSubmission(submissionId);
        Assert.NotEqual("CONFIRMED", correctedRead.GetProperty("currentRepair").GetProperty("finalDecisionResult").GetString());
        Assert.Contains(correctedRead.GetProperty("currentRepair").GetProperty("missingReasons").EnumerateArray(), x => x.GetString() == "FINAL_CONFIRMATION_NOT_EFFECTIVE");
        Assert.NotEqual(afterFinal.GetProperty("finalDecision").GetProperty("decisionId").GetGuid(), afterCorrection.GetProperty("finalDecision").GetProperty("decisionId").GetGuid());
        Assert.Equal(originalManifest.GetRawText(), (await ReadManifest(archived)).GetRawText());
        var refreshedId = await CaptureDossier(new { kind = "DOSSIER", format = "PDF", repairPackageIds = new[] { package } });
        var refreshed = await ReadManifest(refreshedId);
        Assert.Equal("UNAVAILABLE", Acceptance(refreshed));
        Assert.Equal(2, refreshed.GetProperty("sourceRevisions").EnumerateArray().Count(row => row.GetProperty("kind").GetString() == "RepairDecision"));
        if (originalPdf is not null)
        {
            var revisedPdf = await RenderAndRead(refreshedId);
            Assert.False(originalPdf.AsSpan().SequenceEqual(revisedPdf));
            Assert.Equal(originalPdf, await pm.GetByteArrayAsync($"{exports}/{archived}/content"));
        }
        // Accepted responsibility grants exact source reads, not membership in the origin project.
        var receiverPm = await sql.CreateUserAsync("field-reader-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var receiver = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Exact FIELD responsibility read", null, 32648, null, null, DateTimeOffset.UtcNow);
        db.AddRange(receiver, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), receiver.Id, receiverPm.Id, new(2000, 1, 1)));
        await db.SaveChangesAsync();
        using var receivingPm = await Client(receiverPm.Id);
        var obligationId = await db.RepairItems.Where(x => x.Id == item).Select(x => x.ObligationId).SingleAsync();
        var lifeA = $"/api/v1/projects/{source.Project}/lifecycle"; var lifeB = $"/api/v1/projects/{receiver.Id}/lifecycle";
        using var beforeOffer = await supervisor.GetAsync(lifeA);
        var transferScope = (await beforeOffer.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("transferableObligations").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == obligationId);
        using var offered = await Send(supervisor, lifeA + "/obligation-transfers", new { reason = "Exact FIELD read transfer", evidenceFileIds = Array.Empty<Guid>(), obligationId, receivingProjectId = receiver.Id, scopeHash = transferScope.GetProperty("scopeHash").GetString() }, Guid.NewGuid().ToString(), beforeOffer.Headers.ETag!.Tag);
        Assert.True(offered.StatusCode == HttpStatusCode.Created, await offered.Content.ReadAsStringAsync());
        var offer = (await offered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("actions").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "IssueTransfer");
        using var beforeAccept = await supervisor.GetAsync(lifeB);
        using var acceptedTransfer = await Send(supervisor, lifeB + "/obligation-transfer-acceptances", new { reason = "Accept exact FIELD source read", evidenceFileIds = Array.Empty<Guid>(), sourceActionId = offer.GetProperty("id").GetGuid(), obligationId, scopeHash = offer.GetProperty("scopeHash").GetString() }, Guid.NewGuid().ToString(), beforeAccept.Headers.ETag!.Tag);
        Assert.True(acceptedTransfer.StatusCode == HttpStatusCode.Created, await acceptedTransfer.Content.ReadAsStringAsync());
        var hiddenConflict = await pm.GetFromJsonAsync<JsonElement>(root + $"/eligibility?defectId={source.Defect}&scope.physicalRoadId={source.Road}&scope.routeVersionId={source.Route}&scope.segmentSetId={source.Set}&scope.fromMeters=1&scope.toMeters=2&scope.offsetFromMeters=0&scope.offsetToMeters=1");
        Assert.False(hiddenConflict.GetProperty("eligible").GetBoolean());
        Assert.Equal("active_scope_conflict", hiddenConflict.GetProperty("code").GetString());
        foreach (var name in new[] { "obligationId", "packageId", "itemId", "mode", "status" })
            Assert.Equal(JsonValueKind.Null, hiddenConflict.GetProperty(name).ValueKind);
        var receivedPath = $"/api/v1/projects/{receiver.Id}/repair-packages/{package}/items/{item}/source-tasks/{binding.TaskId}/submissions/{submissionId}";
        using var receivedSubmission = await receivingPm.GetAsync(receivedPath);
        Assert.Equal(HttpStatusCode.OK, receivedSubmission.StatusCode);
        Assert.Equal(correctedRead.GetRawText(), (await receivedSubmission.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        Assert.Equal(HttpStatusCode.Forbidden, (await receivingPm.GetAsync(taskPath + "/submissions/" + submissionId)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await receivingPm.GetAsync(receivedPath.Replace(item.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal))).StatusCode);
        var transferredTimeline = await receivingPm.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{receiver.Id}/reports/timeline?aggregateType=Project&aggregateId={receiver.Id}");
        foreach (var action in new[] { "repair_execution_start", "repair_execution_finish", "repair_attempt_reviewed", "repair_final_confirmed", "repair_decision_corrected" })
            Assert.Contains(transferredTimeline.GetProperty("items").EnumerateArray(), x => x.GetProperty("action").GetString() == action);
        Assert.Contains(transferredTimeline.GetProperty("items").EnumerateArray(), x => x.GetProperty("source").GetProperty("type").GetString() == "RepairItem" && x.GetProperty("source").GetProperty("id").GetGuid() == item);
        await db.ProjectMembers.Where(x => x.ProjectId == receiver.Id && x.UserId == receiverPm.Id).ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await receivingPm.GetAsync(receivedPath)).StatusCode);

        // Current project admission denies unknown/unauthorized projects before resource lookup.
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync(itemPath.Replace(source.Project.ToString(), Guid.NewGuid().ToString()))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await pm.GetAsync(itemPath.Replace(package.ToString(), Guid.NewGuid().ToString()))).StatusCode);
        await db.ProjectMembers.Where(x => x.ProjectId == source.Project && x.UserId == source.Pm)
            .ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync(root)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync($"{exports}/{archived}/manifest")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync($"{exports}/{archived}/content")).StatusCode);
        Assert.Single(await db.Set<RepairFieldTaskBinding>().Where(x => x.ItemId == item).ToArrayAsync());
        var currentAssignment = await db.FieldInspectionAssignments.SingleAsync(x => x.Id == binding.AssignmentId);
        currentAssignment.End(DateTimeOffset.UtcNow, "reason readback permission regression");
        await db.SaveChangesAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await crew.GetAsync(taskPath)).StatusCode);

        async Task<Guid> CaptureDossier(object filters)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, exports) { Content = JsonContent.Create(filters) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var response = await pm.SendAsync(request);
            Assert.True(response.StatusCode == HttpStatusCode.Accepted, await response.Content.ReadAsStringAsync());
            return (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        }
        async Task<JsonElement> ReadManifest(Guid exportId)
        {
            using var response = await pm.GetAsync($"{exports}/{exportId}/manifest");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        async Task<byte[]> RenderAndRead(Guid exportId)
        {
            using var serviceScope = factory.Services.CreateScope();
            Assert.True(await serviceScope.ServiceProvider.GetRequiredService<IExportService>().ProcessNextAsync(default));
            using var response = await pm.GetAsync($"{exports}/{exportId}/content");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var bytes = await response.Content.ReadAsByteArrayAsync();
            Assert.True(bytes.AsSpan().StartsWith("%PDF-"u8));
            return bytes;
        }
        string? Acceptance(JsonElement manifest) => manifest.GetProperty("sections").EnumerateArray()
            .Single(row => row.GetProperty("name").GetString() == $"item/{item}/currentAcceptance").GetProperty("availability").GetString();

        async Task<(Guid Start, Guid Finish, JsonElement Receipt)> SignedExecution(HttpClient caller, Guid project, Guid repairItem, Guid taskId, Guid assignmentId, Guid first, Guid actor)
        {
            var device = Guid.NewGuid();
            using var keys = OfflineDeviceKeys.Generate(actor, device.ToString("D"));
            var root = $"/api/v1/projects/{project}/offline";
            using var register = await Send(caller, root + "/devices", new OfflineDeviceRegisterInput(device, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey), Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Created, register.StatusCode);
            var registrationId = (await register.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
            using var snapshotResponse = await Send(caller, root + "/snapshots", new OfflineSnapshotInput(registrationId, taskId), Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.Created, snapshotResponse.StatusCode);
            var snapshot = await snapshotResponse.Content.ReadFromJsonAsync<JsonElement>();
            var snapshotId = snapshot.GetProperty("id").GetGuid(); var taskVersion = snapshot.GetProperty("taskVersion").GetString()!;
            var assessmentId = Guid.NewGuid(); var start = Guid.NewGuid(); var finish = Guid.NewGuid();
            OfflineOperationInput Operation(Guid origin, string kind, Guid[] dependencies, OfflineRepairPayload payload, DateTimeOffset? claimed = null)
            {
                var hash = kind switch
                {
                    "REPAIR_ASSESSMENT" => RepairCoreHash.Assessment(taskId, repairItem, actor, payload.Assessment!),
                    "REPAIR_EXECUTION_START" => RepairCoreHash.ExecutionStart(taskId, repairItem, actor, payload.Start!),
                    "REPAIR_EXECUTION_FINISH" => RepairCoreHash.ExecutionFinish(taskId, repairItem, actor, payload.Finish!),
                    _ => throw new InvalidOperationException()
                };
                return new(1, origin, origin, kind, actor, device, snapshotId, taskId, assignmentId, taskVersion, hash, dependencies, claimed, Repair: payload);
            }
            OfflineTimeAnchor? anchor = null;
            if (timeline is not null)
            {
                using var anchorResponse = await Send(caller, root + "/time-anchors",
                    new OfflineTimeAnchorInput(registrationId, 10000, "MILLISECONDS", noContinuity ? "UNAVAILABLE" : "ANDROID_BOOT_COUNT", noContinuity ? null : "7"), Guid.NewGuid().ToString());
                Assert.True(anchorResponse.StatusCode == HttpStatusCode.Created, await anchorResponse.Content.ReadAsStringAsync());
                anchor = await anchorResponse.Content.ReadFromJsonAsync<OfflineTimeAnchor>();
                Assert.Equal(timeline.GetUtcNow(), anchor!.ServerIssuedAt);
            }
            var claimedStart = anchor?.ServerIssuedAt.AddSeconds(1) ?? DateTimeOffset.UtcNow.AddHours(-3);
            var claimedFinish = anchor?.ServerIssuedAt.AddSeconds(11) ?? claimedStart.AddHours(1);
            var operations = new[]
            {
                Operation(assessmentId, "REPAIR_ASSESSMENT", [], new(repairItem, "assessment", Assessment: new(assessmentId, first, null, null, null, device))),
                Operation(start, "REPAIR_EXECUTION_START", [assessmentId], new(repairItem, "execution-start", Start: new(start, first, claimedStart, assessmentId, device))),
                Operation(finish, "REPAIR_EXECUTION_FINISH", [start], new(repairItem, "execution-finish", Finish: new(finish, start, claimedFinish, device)), claimedFinish)
            };
            if (anchor is not null)
            {
                for (var i = 1; i < operations.Length; i++) operations[i] = operations[i] with
                {
                    SchemaVersion = 2,
                    TimeObservation = new(anchor.Id, anchor.Version, "MILLISECONDS", 10100, i == 1 ? 11100 : 21100, noContinuity ? "UNAVAILABLE" : "ANDROID_BOOT_COUNT", noContinuity ? null : "7", true)
                };
                timeline!.Advance(TimeSpan.FromMinutes(1));
            }
            var batchId = Guid.NewGuid(); var key = Guid.NewGuid().ToString();
            var manifest = OfflineWorkflowEngine.CanonicalManifest(project, batchId, registrationId, operations.Select(OfflineWorkflowEngine.Describe).ToArray());
            var input = new OfflineSignedBatchInput(batchId, registrationId, operations, OfflinePackageAuthentication.SignClaim(manifest, keys));
            if (anchor is not null)
            {
                var foreign = new List<OfflineTimeAnchor>();
                foreach (var otherActor in new[] { actor, source.Pm })
                {
                    using var otherKeys = OfflineDeviceKeys.Generate(otherActor, Guid.NewGuid().ToString("D"));
                    var otherCaller = otherActor == actor ? caller : pm;
                    using var otherReg = await Send(otherCaller, root + "/devices", new OfflineDeviceRegisterInput(Guid.Parse(otherKeys.PublicKeys.DeviceId), otherKeys.PublicKeys.EncryptionPublicKey, otherKeys.PublicKeys.SigningPublicKey), Guid.NewGuid().ToString());
                    Assert.Equal(HttpStatusCode.Created, otherReg.StatusCode);
                    var otherId = (await otherReg.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
                    using var otherAnchor = await Send(otherCaller, root + "/time-anchors", new OfflineTimeAnchorInput(otherId, 10000, "MILLISECONDS", "ANDROID_BOOT_COUNT", "7"), Guid.NewGuid().ToString());
                    Assert.Equal(HttpStatusCode.Created, otherAnchor.StatusCode);
                    foreign.Add((await otherAnchor.Content.ReadFromJsonAsync<OfflineTimeAnchor>())!);
                }
                foreach (var badReference in new[] { "ID", "VERSION", "DEVICE", "ACTOR" })
                {
                    var bad = operations.ToArray(); var observation = bad[1].TimeObservation!;
                    bad[1] = bad[1] with
                    {
                        TimeObservation = badReference switch
                        {
                            "ID" => observation with { AnchorId = Guid.NewGuid() },
                            "VERSION" => observation with { AnchorVersion = new string('0', 64) },
                            _ => observation with { AnchorId = foreign[badReference == "DEVICE" ? 0 : 1].Id, AnchorVersion = foreign[badReference == "DEVICE" ? 0 : 1].Version }
                        }
                    };
                    var badBatch = Guid.NewGuid();
                    var badManifest = OfflineWorkflowEngine.CanonicalManifest(project, badBatch, registrationId, bad.Select(OfflineWorkflowEngine.Describe).ToArray());
                    using var rejectedAnchor = await Send(caller, root + "/sync", new OfflineSignedBatchInput(badBatch, registrationId, bad,
                        OfflinePackageAuthentication.SignClaim(badManifest, keys)), Guid.NewGuid().ToString());
                    Assert.Equal(HttpStatusCode.Conflict, rejectedAnchor.StatusCode);
                    Assert.Equal("offline_time_anchor_invalid", (await rejectedAnchor.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
                    Assert.Empty(await db.Set<RepairExecutionStart>().Where(x => x.ItemId == repairItem).ToArrayAsync());
                }
            }
            HttpClient importer = caller; string importPath = root + "/sync"; object importInput = input;
            using var recipientKeys = handover ? OfflineDeviceKeys.Generate(source.Pm, Guid.NewGuid().ToString("D")) : null;
            if (recipientKeys is not null)
            {
                using var recipientRegistration = await Send(pm, root + "/devices", new OfflineDeviceRegisterInput(Guid.Parse(recipientKeys.PublicKeys.DeviceId), recipientKeys.PublicKeys.EncryptionPublicKey, recipientKeys.PublicKeys.SigningPublicKey), Guid.NewGuid().ToString());
                Assert.Equal(HttpStatusCode.Created, recipientRegistration.StatusCode);
                var recipientId = (await recipientRegistration.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
                var attached = OfflineWorkflowEngine.CanonicalAttachedPayload(batchId, registrationId, operations, input.Signature);
                var hash = Convert.ToHexString(SHA256.HashData(attached)).ToLowerInvariant(); var transferId = Guid.NewGuid();
                var header = OfflinePackageHeader.Create(transferId, project, actor, device.ToString("D"), operations.Select(x => x.OriginId).ToArray(), hash);
                var encrypted = OfflineHandoverCrypto.Seal(header, attached, keys, [recipientKeys.PublicKeys]);
                var descriptors = operations.Select(OfflineWorkflowEngine.Describe).ToArray();
                using var exportTransfer = await Send(caller, root + "/packages/export", new OfflinePackageExportInput(H5EncryptedPackageDto.FromDomain(encrypted), new(batchId, registrationId, descriptors, input.Signature)), Guid.NewGuid().ToString());
                Assert.True(exportTransfer.StatusCode == HttpStatusCode.Created, await exportTransfer.Content.ReadAsStringAsync());
                using var grant = await Send(supervisor, root + "/grants", new OfflineHandoverGrantInput(transferId, recipientId, descriptors.Select(x => new OfflineGrantItemScope(x.OriginId, x.Kind, x.CorePayloadHash, x.EnvelopeHash, taskId, assignmentId, snapshotId, repairItem)).ToArray(), "Receive original signed NORMAL execution as data only"), Guid.NewGuid().ToString());
                Assert.True(grant.StatusCode == HttpStatusCode.Created, await grant.Content.ReadAsStringAsync());
                var grantId = (await grant.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid(); var importedBatchId = Guid.NewGuid();
                var endorsement = OfflineRecipientEndorsement.CanonicalClaim(new(project, transferId, grantId, importedBatchId, recipientId, hash));
                importInput = new OfflinePackageImportInput(importedBatchId, transferId, grantId, recipientId, operations, input.Signature, OfflinePackageAuthentication.SignClaim(endorsement, recipientKeys));
                importer = pm; importPath = root + "/import";
            }
            using var synced = await Send(importer, importPath, importInput, key); Assert.True(synced.StatusCode == HttpStatusCode.OK, await synced.Content.ReadAsStringAsync());
            var receipt = await synced.Content.ReadAsStringAsync();
            var parsed = JsonDocument.Parse(receipt).RootElement.Clone();
            Assert.Equal(3, parsed.GetProperty("items").GetArrayLength());
            Assert.All(parsed.GetProperty("items").EnumerateArray(), x => Assert.True(x.GetProperty("durableAcknowledgment").GetBoolean(), x.GetRawText()));
            using var replay = await Send(importer, importPath, importInput, key); Assert.Equal(receipt, await replay.Content.ReadAsStringAsync());
            if (anchor is not null)
            {
                foreach (var timed in parsed.GetProperty("items").EnumerateArray().Where(x => x.GetProperty("kind").GetString() != "REPAIR_ASSESSMENT"))
                {
                    var assessment = timed.GetProperty("admission").GetProperty("timeAssessment");
                    Assert.Equal(expectedTiming, assessment.GetProperty("status").GetString());
                    Assert.False(assessment.GetProperty("originalTimeVerified").GetBoolean());
                    Assert.Equal(JsonValueKind.Null, assessment.GetProperty("uncertaintyMilliseconds").ValueKind);
                }
                if (!handover)
                {
                    var changed = operations.ToArray(); changed[2] = changed[2] with { TimeObservation = changed[2].TimeObservation! with { EventMonotonicMilliseconds = 21101 } };
                    var changedManifest = OfflineWorkflowEngine.CanonicalManifest(project, batchId, registrationId, changed.Select(OfflineWorkflowEngine.Describe).ToArray());
                    using var conflict = await Send(caller, root + "/sync", new OfflineSignedBatchInput(batchId, registrationId, changed,
                        OfflinePackageAuthentication.SignClaim(changedManifest, keys)), Guid.NewGuid().ToString());
                    Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
                    Assert.Equal("origin_content_conflict", (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
                    using var badSignature = await Send(caller, root + "/sync", input with { Operations = changed }, Guid.NewGuid().ToString());
                    Assert.Equal(HttpStatusCode.BadRequest, badSignature.StatusCode);
                }
            }
            return (start, finish, parsed);
        }

        async Task<StoredFile> UploadAfter(HttpClient caller, Guid project, Guid taskId)
        {
            var photo = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j1ioAAAAASUVORK5CYII=");
            var hash = Convert.ToHexString(SHA256.HashData(photo)).ToLowerInvariant();
            using var created = await Send(caller, "/api/v1/uploads", new { purpose = "AFTER", projectId = project, targetId = taskId, fileName = "after.png", mediaType = "image/png", sizeBytes = photo.Length, checksumSha256 = hash }, Guid.NewGuid().ToString());
            Assert.True(created.StatusCode == HttpStatusCode.Created, await created.Content.ReadAsStringAsync());
            var body = await created.Content.ReadFromJsonAsync<JsonElement>(); var uploadId = body.GetProperty("id").GetGuid(); var fileId = body.GetProperty("fileId").GetGuid();
            using var urls = await Send(caller, $"/api/v1/uploads/{uploadId}/part-urls", new { partNumbers = new[] { 1 } }, Guid.NewGuid().ToString());
            Assert.Equal(HttpStatusCode.OK, urls.StatusCode);
            using var storage = new HttpClient(); using var bytes = new ByteArrayContent(photo);
            using var put = await storage.PutAsync((await urls.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("parts")[0].GetProperty("url").GetString(), bytes); put.EnsureSuccessStatusCode();
            var session = await caller.GetFromJsonAsync<JsonElement>($"/api/v1/uploads/{uploadId}");
            using var complete = await Send(caller, $"/api/v1/uploads/{uploadId}/complete", new { parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } }, checksumSha256 = hash }, Guid.NewGuid().ToString(), '"' + session.GetProperty("version").GetString() + '"');
            Assert.True(complete.StatusCode == HttpStatusCode.Accepted, await complete.Content.ReadAsStringAsync());
            if (invalidAfter == "NOT_VERIFIED") return await db.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
            // Invoke the production verifier for this exact session against the owned MinIO.
            await using (var scope = factory.Services.CreateAsyncScope())
                Assert.Equal(RoadGuardSystem.Repositories.Files.UploadPersistenceStatus.Success,
                    await scope.ServiceProvider.GetRequiredService<RoadGuardSystem.Repositories.Files.IUploadRepository>().VerifyAsync(uploadId));
            Assert.Equal(UploadSessionStatus.Verified, (await db.UploadSessions.AsNoTracking().SingleAsync(x => x.Id == uploadId)).Status);
            using var content = await caller.GetAsync($"/api/v1/files/{fileId}/content");
            Assert.True(content.StatusCode == HttpStatusCode.OK, await content.Content.ReadAsStringAsync());
            Assert.Equal(photo, await content.Content.ReadAsByteArrayAsync());
            return await db.Files.AsNoTracking().SingleAsync(x => x.Id == fileId);
        }

        async Task<HttpClient> Client(Guid actor)
        {
            var user = await db.Users.AsNoTracking().SingleAsync(x => x.Id == actor);
            var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
            var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "Current1!" });
            Assert.Equal(HttpStatusCode.OK, login.StatusCode);
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
                (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
            return client;
        }
    }

    [Fact]
    public async Task CrewReviewReasonSwaggerIsNullableAndExistingDtoDefaultsRemainCompatible()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var swagger = factory.Services.GetRequiredService<Swashbuckle.AspNetCore.Swagger.ISwaggerProvider>().GetSwagger("v1");
        if (Environment.GetEnvironmentVariable("RG_NORMAL_TIME_SWAGGER") is { } swaggerOutput)
        {
            using var document = new StringWriter();
            var writer = new Microsoft.OpenApi.Writers.OpenApiJsonWriter(document);
            swagger.SerializeAsV3(writer);
            await File.WriteAllTextAsync(swaggerOutput, document.ToString());
        }
        Assert.True(swagger.Components.Schemas["CrewRepairContextFact"].Properties.ContainsKey("executionTime"));
        Assert.True(swagger.Components.Schemas["RepairItemView"].Properties.ContainsKey("executionTime"));
        var time = swagger.Components.Schemas["RepairExecutionEventTimeFact"];
        Assert.True(time.Properties["verifiedOriginalAt"].Nullable);
        Assert.True(time.Properties.ContainsKey("claimedAt")); Assert.True(time.Properties.ContainsKey("serverReceivedAt"));
        var review = swagger.Components.Schemas["CrewRepairReviewFact"];
        Assert.True(review.Properties["reason"].Nullable);
        Assert.Contains("SUPPLEMENT", review.Properties["reason"].Description);
        Assert.True(review.Properties.ContainsKey("reviewId")); Assert.True(review.Properties.ContainsKey("decision"));
        var legacy = new RoadGuardSystem.DTOs.Inspections.CrewRepairContext(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
            "NORMAL", "Rework", "version", "plan", "checklist",
            new(Guid.NewGuid(), Guid.NewGuid(), new(Guid.NewGuid(), "SUPPLEMENT")));
        RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections.CrewRepairContextFact persisted = legacy;
        Assert.Null(persisted.Attempt!.Review!.Reason);
        RoadGuardSystem.DTOs.Inspections.CrewRepairContext restored = persisted;
        Assert.Null(restored.Attempt!.Review!.Reason);
        Assert.Equal(legacy.Attempt!.Review!.ReviewId, restored.Attempt.Review.ReviewId);
    }

    private sealed class AnchorClock(DateTimeOffset at) : TimeProvider
    {
        private long elapsed;
        public override DateTimeOffset GetUtcNow() => at.AddTicks(Interlocked.Read(ref elapsed));
        public void Advance(TimeSpan duration) => Interlocked.Add(ref elapsed, duration.Ticks);
    }

    private static Task<HttpResponseMessage> Send(HttpClient client, string path, object input, string key, string? etag = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key);
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        return client.SendAsync(request);
    }

    private static async Task<string> Version(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        return response.Headers.ETag!.ToString();
    }
}
