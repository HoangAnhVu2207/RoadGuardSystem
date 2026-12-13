using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Offline;

public sealed partial class ND01OriginalWindowHttpTests
{
    private static readonly JsonSerializerOptions JourneyJson = new(JsonSerializerDefaults.Web);

    private async Task Journey(AuthenticationWebApplicationFactory factory, RoadGuardDbContext db,
        ND01OriginalWindowFixture.State state, string crewName, string pmName, string supervisorName, bool fullSigned,
        Func<Guid, Guid, Guid, string, string, Task<StoredFile>> upload, string? scenario, ExecutionTestClock? workClock, bool locationRework)
    {
        using var crew = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var pm = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var supervisor = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(crew, crewName);
        await H5OfflinePositiveHttpTests.LoginAsync(pm, pmName);
        await H5OfflinePositiveHttpTests.LoginAsync(supervisor, supervisorName);
        var root = $"/api/v1/projects/{state.Source.Project}";
        var itemPath = root + $"/repair-packages/{state.Package}/items/{state.Item}";
        var execution = itemPath + $"/tasks/{state.First.TaskId}";
        var taskPath = root + $"/field-inspection-tasks/{state.First.TaskId}";
        var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
        var beforeTime = (await Read(pm, itemPath)).GetProperty("executionTime");
        Assert.Equal(new[] { "START_NOT_RECORDED", "FINISH_NOT_RECORDED" }, Strings(beforeTime.GetProperty("missingReasons")));
        Assert.Equal(state.Expiry, beforeTime.GetProperty("fastTrack").GetProperty("executionExpiresAt").GetDateTimeOffset());

        // Re-capture the existing assessment through signed HTTP admission; no acceptance/time exception.
        var stored = await db.Set<RepairMeasurementAssessment>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
        var origin = Guid.NewGuid();
        var assessment = JsonSerializer.Deserialize<RepairMeasurementAssessmentInput>(stored.PayloadJson, JourneyJson)! with { OriginId = origin, DeviceId = state.Device.DeviceId };
        var operation = state.Operation with
        {
            OriginId = origin,
            EffectId = origin,
            Kind = "REPAIR_ASSESSMENT",
            CorePayloadHash = RepairCoreHash.Assessment(binding.TaskId, state.Item, state.Source.Crew, assessment),
            Repair = new(state.Item, "assessment", Assessment: assessment)
        };
        await Sync(operation);
        Guid startId;
        Guid finishId;
        var signedStart = fullSigned && scenario?.StartsWith("ONLINE_", StringComparison.Ordinal) != true;
        var signedFinish = fullSigned && scenario != "SIGNED_ONLINE";
        if (fullSigned)
        {
            using var anchorResponse = await H5OfflinePositiveHttpTests.PostAsync(crew, root + "/offline/time-anchors",
                new OfflineTimeAnchorInput(state.Device.Id, 0, "MILLISECONDS", "ANDROID_BOOT_COUNT", "7"));
            var anchor = JsonSerializer.Deserialize<OfflineTimeAnchor>((await Wire(anchorResponse, 201)).GetRawText(), JourneyJson)!;
            var received = (long)Math.Ceiling((anchor.ServerIssuedAt - anchor.ServerObservedAt).TotalMilliseconds);
            var startOrigin = Guid.NewGuid();
            var start = new RepairExecutionStartInput(startOrigin, state.First.Id, DateTimeOffset.UtcNow, origin, state.Device.DeviceId);
            if (signedStart) await Sync(state.Operation with
            {
                OriginId = startOrigin,
                EffectId = startOrigin,
                CorePayloadHash = RepairCoreHash.ExecutionStart(binding.TaskId, state.Item, state.Source.Crew, start),
                Repair = new(state.Item, "execution-start", Start: start),
                SchemaVersion = 2,
                TimeObservation = new(anchor.Id, anchor.Version, "MILLISECONDS", received, received, "ANDROID_BOOT_COUNT", "7", true)
            });
            startId = signedStart ? startOrigin : (await Post(crew, execution + "/execution-start", start)).GetProperty("id").GetGuid();
            var onlyStart = (await Read(crew, taskPath)).GetProperty("repairContext").GetProperty("executionTime");
            Assert.Equal(signedStart ? new[] { "START_ORIGINAL_TIME_UNVERIFIED", "FINISH_NOT_RECORDED" } : new[] { "FINISH_NOT_RECORDED" }, Strings(onlyStart.GetProperty("missingReasons")));
            if (scenario?.EndsWith("LATE_FINISH", StringComparison.Ordinal) == true) workClock!.Current = state.Expiry.AddSeconds(1);
            var finishOrigin = Guid.NewGuid();
            var finish = new RepairExecutionFinishInput(finishOrigin, startId, DateTimeOffset.UtcNow, state.Device.DeviceId);
            if (signedFinish) await Sync(state.Operation with
            {
                OriginId = finishOrigin,
                EffectId = finishOrigin,
                Kind = "REPAIR_EXECUTION_FINISH",
                CorePayloadHash = RepairCoreHash.ExecutionFinish(binding.TaskId, state.Item, state.Source.Crew, finish),
                Repair = new(state.Item, "execution-finish", Finish: finish),
                SchemaVersion = 2,
                TimeObservation = new(anchor.Id, anchor.Version, "MILLISECONDS", received, received, "ANDROID_BOOT_COUNT", "7", true)
            });
            finishId = signedFinish ? finishOrigin : (await Post(crew, execution + "/execution-finish", finish)).GetProperty("id").GetGuid();
        }
        else
        {
            var start = await Post(crew, execution + "/execution-start", new RepairExecutionStartInput(Guid.NewGuid(), state.First.Id, DateTimeOffset.UtcNow, origin));
            startId = start.GetProperty("id").GetGuid();
            var finish = await Post(crew, execution + "/execution-finish", new RepairExecutionFinishInput(Guid.NewGuid(), startId, DateTimeOffset.UtcNow));
            finishId = finish.GetProperty("id").GetGuid();
            Assert.Equal("SERVER_ONLINE", finish.GetProperty("timeProvenance").GetString());
        }
        var after = await upload(state.Source.Project, binding.TaskId, state.Source.Crew, "AFTER", "image/jpeg");
        var capturedAt = DateTimeOffset.UtcNow;
        var payload = new
        {
            originId = Guid.NewGuid(),
            parentSubmissionId = (Guid?)null,
            startOriginId = state.First.Id,
            captureType = "REPAIR_CLAIM",
            repaired = true,
            measurements = new[] { new { sampleId = "depth", type = "DepressionDepth", value = 0, state = "KNOWN", dimension = "LENGTH", unit = "mm", locationReason = "on road", instrument = "gauge", method = "measurement" } },
            evidence = new[] { new { captureOriginId = Guid.NewGuid(), fileId = after.Id, purpose = "AFTER", checksumSha256 = after.Checksum, mediaType = after.MimeType, capturedAt, attemptChecklist = "POST_REPAIR_CAPTURE",
                coordinates = locationRework ? new { longitude = 105.0012, latitude = 0, accuracyMeters = 4, source = "GPS", acquiredAt = capturedAt } : null } },
            locationProof = new { kind = "POSITION_CHECKLIST", checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", observedRouteVersionId = state.Source.Route, observedChainageMeters = 1 }
        };
        var submission = await Post(crew, taskPath + "/submissions", payload, task: true);
        var submissionId = submission.GetProperty("id").GetGuid();
        await Post(crew, execution + "/attempts", new RepairAttemptSubmitInput(submissionId, submission.GetProperty("contentHash").GetString()!, finishId));

        if (locationRework)
        {
            var detail = await Read(pm, itemPath + $"/source-tasks/{binding.TaskId}/submissions/{submissionId}");
            var warning = detail.GetProperty("locationComparison");
            Assert.Equal("OUTSIDE_THRESHOLD", warning.GetProperty("status").GetString());
            Assert.Equal(100, warning.GetProperty("thresholdMeters").GetDouble());
            Assert.InRange(warning.GetProperty("distanceMeters").GetDouble(), 132, 135);
            Assert.Equal(fullSigned ? "SIGNED_CLAIMED_EXECUTION" : "VERIFIED_EXECUTION", warning.GetProperty("timeBasis").GetString());

            var pmEmail = await db.Users.Where(row => row.Id == state.Source.Pm).Select(row => row.Email!).SingleAsync();
            using var pmWeb = await WebCookieTestClient.Login(factory, pmEmail);
            var itemVersion = (await Read(pm, itemPath)).GetProperty("version").GetString();
            using var successor = await H5OfflinePositiveHttpTests.PostAsync(pmWeb, itemPath + "/normal-successors",
                new RepairNormalContinuationInput("Thi công tại vị trí đã giao", "v1", "Đã thi công ở vị trí khác", null), itemVersion);
            Assert.Equal("submitted_or_finished_history_requires_intake_review", (await Wire(successor, 409)).GetProperty("code").GetString());
            var firstLink = await db.Set<RepairAttemptSubmissionLink>().AsNoTracking().SingleAsync(row => row.SubmissionId == submissionId);
            const string reason = "Kiểm tra lại tọa độ ảnh của lần sửa hiện tại.";
            var reviewed = await Post(pmWeb, execution + "/attempts/reviews", new RepairAttemptReviewInput(submissionId, "SUPPLEMENT", reason));
            Assert.Equal("SUPPLEMENT", reviewed.GetProperty("decision").GetString());
            var crewTask = await Read(crew, taskPath);
            Assert.Equal("SupplementRequired", crewTask.GetProperty("status").GetString());
            var crewReview = crewTask.GetProperty("repairContext").GetProperty("attempt").GetProperty("review");
            Assert.Equal(reason, crewReview.GetProperty("reason").GetString());

            var revised = await Post(crew, taskPath + "/submissions", payload with { originId = Guid.NewGuid(), parentSubmissionId = submissionId }, task: true);
            var revisedId = revised.GetProperty("id").GetGuid();
            await Post(crew, execution + "/attempts/supplements", new { fieldSubmissionId = revisedId, expectedContentHash = revised.GetProperty("contentHash").GetString() });
            var revisedLink = await db.Set<RepairAttemptSubmissionLink>().AsNoTracking().SingleAsync(row => row.SubmissionId == revisedId);
            Assert.Equal(firstLink.AttemptId, revisedLink.AttemptId);
            Assert.Equal(firstLink.ExecutionFinishId, revisedLink.ExecutionFinishId);
            Assert.Equal("Submitted", (await Read(pm, itemPath)).GetProperty("state").GetString());
            var historic = await Read(pm, itemPath + $"/source-tasks/{binding.TaskId}/submissions/{submissionId}");
            Assert.Equal(warning.GetRawText(), historic.GetProperty("locationComparison").GetRawText());
            return;
        }

        var beforeReviewVersion = (await Read(pm, itemPath)).GetProperty("version").GetString();
        var beforeCounts = await Counts();
        var current = await Read(crew, taskPath);
        var time = current.GetProperty("repairContext").GetProperty("executionTime");
        Assert.Equal(fullSigned ? "INCOMPLETE" : "TIME_SOURCES_ESTABLISHED", time.GetProperty("fastTrack").GetProperty("timeReadiness").GetString());
        Assert.Equal("HYBRID", time.GetProperty("fastTrack").GetProperty("supportedWorkflow").GetString());
        Assert.False(time.TryGetProperty("normalOfflineReview", out _));
        Assert.Equal(state.Authorization, time.GetProperty("fastTrack").GetProperty("authorizationId").GetGuid());
        Assert.Equal(state.Expiry, time.GetProperty("fastTrack").GetProperty("executionExpiresAt").GetDateTimeOffset());
        Assert.Equal(startId, time.GetProperty("start").GetProperty("effectId").GetGuid());
        foreach (var name in new[] { "start", "finish" })
        {
            var signedEvent = name == "start" ? signedStart : signedFinish;
            var e = time.GetProperty(name);
            Assert.Equal(signedEvent ? "UNCERTAIN" : "VERIFIED_ONLINE", e.GetProperty("timeProvenance").GetString());
            Assert.Equal(signedEvent, e.GetProperty("verifiedOriginalAt").ValueKind == JsonValueKind.Null);
            if (signedEvent)
            {
                Assert.True(e.GetProperty("sync").GetProperty("durableAcknowledgment").GetBoolean());
                Assert.Equal(name == "finish" && !signedStart ? "INSUFFICIENT" : "CONSISTENT_UNDER_ASSUMPTIONS", e.GetProperty("timeAssessment").GetProperty("status").GetString());
                Assert.False(e.GetProperty("timeAssessment").GetProperty("originalTimeVerified").GetBoolean());
            }
            else Assert.False(e.TryGetProperty("sync", out _));
        }
        Assert.Equal(fullSigned ? "NO_SUPPORTED_PROOF_SOURCE" : "NOT_REQUIRED", time.GetProperty("reconciliationAvailability").GetString());
        Assert.Equal(Strings(time.GetProperty("missingReasons")), Strings((await Read(pm, itemPath)).GetProperty("executionTime").GetProperty("missingReasons")));
        using var fresh = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(fresh, crewName);
        Assert.Equal(Strings(time.GetProperty("missingReasons")), Strings((await Read(fresh, taskPath)).GetProperty("repairContext").GetProperty("executionTime").GetProperty("missingReasons")));
        Assert.Equal(beforeReviewVersion, (await Read(pm, itemPath)).GetProperty("version").GetString());
        Assert.Equal(beforeCounts, await Counts());
        // Supervisor task read remains allowed, but Crew-only repairContext is not exposed.
        Assert.Equal(JsonValueKind.Null, (await Read(supervisor, taskPath)).GetProperty("repairContext").ValueKind);
        var stranger = await fixture.CreateUserAsync("ft-stranger-" + Guid.NewGuid(), "Current1!", RoadGuardSystem.aBusinessObjects.Commons.UserRoleCode.RepairCrew);
        using var strangerClient = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(strangerClient, stranger.UserName!);
        using var forbiddenRead = await strangerClient.GetAsync(taskPath);
        Assert.Equal(HttpStatusCode.Forbidden, forbiddenRead.StatusCode);

        var accept = new RepairAttemptReviewInput(submission.GetProperty("id").GetGuid(), "ACCEPT", "Review current effective AFTER evidence");
        if (fullSigned)
        {
            Assert.Equal((signedStart ? new[] { "START_ORIGINAL_TIME_UNVERIFIED" } : Array.Empty<string>())
                .Concat(signedFinish ? new[] { "FINISH_ORIGINAL_TIME_UNVERIFIED" } : Array.Empty<string>()).Append("ATTEMPT_TIME_UNVERIFIED").ToArray(), Strings(time.GetProperty("missingReasons")));
            foreach (var request in new[] { accept, accept with { NormalOfflineAcceptance = new(NormalOfflineAcceptance.Policy, true, true, true) } })
            {
                using var response = await H5OfflinePositiveHttpTests.PostAsync(pm, execution + "/attempts/reviews", request, beforeReviewVersion);
                var error = await Wire(response, 409);
                Assert.Equal(request.NormalOfflineAcceptance is null ? "repair_review_source_insufficient" : "normal_offline_review_not_applicable", error.GetProperty("code").GetString());
            }
            Assert.Equal(beforeCounts, await Counts());
            Assert.Equal(beforeReviewVersion, (await Read(pm, itemPath)).GetProperty("version").GetString());
            Assert.Equal("Submitted", (await Read(pm, itemPath)).GetProperty("state").GetString());
            if (scenario is not null)
            {
                var reconciliation = time.GetProperty("fastTrack").GetProperty("timeReconciliation");
                Assert.Equal(scenario.StartsWith("SIGNED_SIGNED", StringComparison.Ordinal) ? "FULL_SIGNED" : "MIXED", reconciliation.GetProperty("eventPattern").GetString());
                Assert.Equal(scenario.EndsWith("LATE_FINISH", StringComparison.Ordinal) ? "FINISH_RECEIVED_AFTER_WINDOW" : "ADMISSIONS_IN_WINDOW", reconciliation.GetProperty("status").GetString());
                Assert.False(time.GetProperty("fastTrack").GetProperty("offlineReview").GetProperty("eligible").GetBoolean());
            }
            await AcceptSignedResult(factory, db, state, pmName, crew, supervisor, pm, itemPath, taskPath, execution, accept, scenario is not null, signedStart, signedFinish);
        }
        else
        {
            using var offlineOnOnline = await H5OfflinePositiveHttpTests.PostAsync(pm, execution + "/attempts/reviews",
                accept with { FastTrackOfflineAcceptance = new(FastTrackOfflineAcceptance.Policy, true, true, true, true) }, beforeReviewVersion);
            Assert.Equal("fast_track_offline_execution_source_required", (await Wire(offlineOnOnline, 409)).GetProperty("code").GetString());
            var key = Guid.NewGuid().ToString();
            using var accepted = await Review(key);
            var result = await Wire(accepted, 201);
            Assert.Equal("ACCEPT", result.GetProperty("decision").GetString());
            using var replay = await Review(key);
            Assert.Equal(result.GetRawText(), (await Wire(replay, 200)).GetRawText());
            Assert.Equal("Reviewed", (await Read(pm, itemPath)).GetProperty("state").GetString());
            Assert.Equal(1, await db.Set<RepairAttemptReview>().CountAsync(x => x.ItemId == state.Item));
            Task<HttpResponseMessage> Review(string replayKey)
            {
                var request = new HttpRequestMessage(HttpMethod.Post, execution + "/attempts/reviews") { Content = JsonContent.Create(accept) };
                request.Headers.Add("Idempotency-Key", replayKey);
                request.Headers.TryAddWithoutValidation("If-Match", "\"" + beforeReviewVersion + "\"");
                return pm.SendAsync(request);
            }
        }
        Assert.Equal(1, await db.Set<RepairExecutionStart>().CountAsync(x => x.ItemId == state.Item));
        Assert.Equal(1, await db.Set<RepairExecutionFinish>().CountAsync(x => x.ItemId == state.Item));
        output.WriteLine($"FastTrack {(fullSigned ? "full-signed strict ACCEPT blocked; explicit evidence result accepted with original time unverified" : "hybrid ACCEPTED")}: SQL + real MinIO; HTTP in-process TestServer; no Android/runtime acceptance.");

        async Task Sync(OfflineOperationInput op)
        {
            using var snapshotResponse = await H5OfflinePositiveHttpTests.PostAsync(crew, root + "/offline/snapshots", new OfflineSnapshotInput(state.Device.Id, binding.TaskId));
            var snapshot = await Wire(snapshotResponse, 201);
            op = op with { SnapshotId = snapshot.GetProperty("id").GetGuid(), TaskVersion = snapshot.GetProperty("taskVersion").GetString()! };
            var batch = Guid.NewGuid();
            var manifest = OfflineWorkflowEngine.CanonicalManifest(state.Source.Project, batch, state.Device.Id, [OfflineWorkflowEngine.Describe(op)]);
            var input = new OfflineSignedBatchInput(batch, state.Device.Id, [op], OfflinePackageAuthentication.SignClaim(manifest, state.Keys));
            for (var i = 0; i < 2; i++)
            {
                using var response = await H5OfflinePositiveHttpTests.PostAsync(crew, root + "/offline/sync", input);
                var result = (await Wire(response, 200)).GetProperty("items")[0];
                Assert.True(result.GetProperty("durableAcknowledgment").GetBoolean(), result.GetRawText());
                Assert.Equal(op.EffectId, result.GetProperty("effectId").GetGuid());
            }
        }
        async Task<JsonElement> Post(HttpClient client, string path, object body, bool task = false)
        {
            var version = (await Read(task ? crew : pm, task ? taskPath : itemPath)).GetProperty("version").GetString();
            using var response = await H5OfflinePositiveHttpTests.PostAsync(client, path, body, version);
            return await Wire(response, 201);
        }
        async Task<string> Counts() => $"{await db.Set<RepairAttemptReview>().CountAsync(x => x.ItemId == state.Item)}:{await db.Set<OfflineOperationResult>().CountAsync(x => x.ProjectId == state.Source.Project)}:{await db.AuditLogs.CountAsync()}";
    }

    private static string?[] Strings(JsonElement value) => value.EnumerateArray().Select(x => x.GetString()).ToArray();
    private static async Task<JsonElement> Read(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return await Wire(response, 200);
    }
    private static async Task<JsonElement> Wire(HttpResponseMessage response, int status)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {raw}");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
}
