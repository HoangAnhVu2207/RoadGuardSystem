using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Offline;

public sealed partial class ND01OriginalWindowHttpTests
{
    private async Task LateClaimJourney(AuthenticationWebApplicationFactory factory, RoadGuardDbContext db,
        ND01OriginalWindowFixture.State state, string crewName, string pmName, string supervisorName, string reporterName,
        Func<Guid, Guid, Guid, string, string, Task<StoredFile>> upload, ExecutionTestClock workClock, string decision)
    {
        using var crew = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var pm = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var supervisor = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var anonymous = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(crew, crewName);
        await H5OfflinePositiveHttpTests.LoginAsync(pm, pmName);
        await H5OfflinePositiveHttpTests.LoginAsync(supervisor, supervisorName);
        if (Environment.GetEnvironmentVariable("RG_LATE_CLAIM_SCHEMA") is { } schemaOutput)
            await File.WriteAllTextAsync(schemaOutput, JsonSerializer.Serialize(await RoadGuardSystem.Repositories.Seeding.Sandbox.SandboxSeedGuard.ReadSchemaAsync(db)));
        var root = $"/api/v1/projects/{state.Source.Project}";
        var itemPath = root + $"/repair-packages/{state.Package}/items/{state.Item}";
        var route = itemPath + $"/tasks/{state.First.TaskId}/late-claims";
        var before = (await Read(pm, itemPath)).GetProperty("version").GetString();
        var withinWindow = decision == "PENDING_BEFORE_RESTART_WITHIN_WINDOW";
        var start = state.Operation;
        OfflineOperationInput? pendingAssessment = null;
        var capture = Guid.NewGuid();
        var photo = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j1ioAAAAASUVORK5CYII=");
        var checksum = Convert.ToHexString(SHA256.HashData(photo)).ToLowerInvariant();
        if (decision.StartsWith("PENDING_BEFORE", StringComparison.Ordinal))
        {
            workClock.Current = state.Expiry.AddMinutes(-2);
            var stored = await db.Set<RepairMeasurementAssessment>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
            var assessmentId = Guid.NewGuid();
            var storedInput = JsonSerializer.Deserialize<RepairMeasurementAssessmentInput>(stored.PayloadJson, JourneyJson)!;
            var assessment = storedInput with
            {
                OriginId = assessmentId,
                DeviceId = state.Device.DeviceId,
                StopConditions = decision == "PENDING_BEFORE_INELIGIBLE" ? new() { ["DANGER"] = true } : storedInput.StopConditions,
                Evidence = [new(capture, null, "BEFORE", checksum, "image/png", workClock.Current, "position and depth", photo.Length)]
            };
            pendingAssessment = start with
            {
                OriginId = assessmentId,
                EffectId = assessmentId,
                Kind = "REPAIR_ASSESSMENT",
                CorePayloadHash = RepairCoreHash.Assessment(start.TaskId, state.Item, state.Source.Crew, assessment),
                Repair = new(state.Item, "assessment", Assessment: assessment)
            };
            var startInput = start.Repair!.Start! with { AssessmentId = assessmentId, ClaimedAt = workClock.Current.Value.AddSeconds(-1) };
            start = start with
            {
                Dependencies = [assessmentId],
                CorePayloadHash = RepairCoreHash.ExecutionStart(start.TaskId, state.Item, state.Source.Crew, startInput),
                Repair = new(state.Item, "execution-start", Start: startInput)
            };
        }
        var endId = Guid.NewGuid();
        var end = new RepairExecutionFinishInput(endId, start.EffectId, start.Repair!.Start!.ClaimedAt.AddTicks(1), state.Device.DeviceId);
        var finish = start with
        {
            OriginId = endId,
            EffectId = endId,
            Kind = "REPAIR_EXECUTION_FINISH",
            Dependencies = [start.OriginId],
            CorePayloadHash = RepairCoreHash.ExecutionFinish(state.First.TaskId, state.Item, state.Source.Crew, end),
            Repair = new(state.Item, "execution-finish", Finish: end)
        };
        var batchId = Guid.NewGuid();
        OfflineOperationInput[] operations = pendingAssessment is null ? [start, finish] : [pendingAssessment, start, finish];
        var manifest = OfflineWorkflowEngine.CanonicalManifest(state.Source.Project, batchId, state.Device.Id,
            operations.Select(OfflineWorkflowEngine.Describe).ToArray());
        var batch = new OfflineSignedBatchInput(batchId, state.Device.Id, operations, OfflinePackageAuthentication.SignClaim(manifest, state.Keys));
        var syncPath = root + "/offline/sync";
        if (pendingAssessment is not null)
        {
            var firstSync = await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, syncPath, batch), 200);
            var staged = firstSync.GetProperty("items");
            Assert.Equal("evidence_upload_required", staged[0].GetProperty("code").GetString());
            Assert.Equal("dependency_not_committed", staged[1].GetProperty("code").GetString());
            Assert.All(staged.EnumerateArray(), x => Assert.False(x.GetProperty("durableAcknowledgment").GetBoolean()));
            var admissionId = staged[0].GetProperty("admission").GetProperty("id").GetGuid();
            var uploadInput = new
            {
                admissionId,
                captureOriginId = capture,
                upload = new
                {
                    purpose = "BEFORE",
                    projectId = state.Source.Project,
                    targetId = start.TaskId,
                    fileName = "offline-before.png",
                    mediaType = "image/png",
                    sizeBytes = photo.Length,
                    checksumSha256 = checksum
                }
            };
            var uploadSession = await Send(crew, "/api/v1/offline/uploads", uploadInput, 201);
            var restart = decision == "PENDING_BEFORE" || decision.StartsWith("PENDING_BEFORE_RESTART_", StringComparison.Ordinal);
            var oldUpload = uploadSession.GetProperty("id").GetGuid();
            var originalFile = uploadSession.GetProperty("fileId").GetGuid();
            var initialExpiry = uploadSession.GetProperty("expiresAt").GetDateTimeOffset();
            const string offlineUploadPath = "/api/v1/offline/uploads";
            var partRequest = new { partNumbers = new[] { 1 } };
            string? orphanId = null;
            var originalKey = $"uploads/{originalFile:N}";
            if (restart)
            {
                var replacement = new { uploadInput.admissionId, uploadInput.captureOriginId, uploadInput.upload, restartUploadId = oldUpload };
                await Send(crew, offlineUploadPath, replacement, 404);
                await using (var services = factory.Services.CreateAsyncScope())
                    orphanId = await services.ServiceProvider.GetRequiredService<IUploadObjectStorage>().InitiateAsync(originalKey, "image/png");
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE UploadSessions SET Status=5, FailureCode='upload_cancelled', MultipartPhase='TERMINAL', MultipartFence={Guid.NewGuid()} WHERE Id={oldUpload}");
                await Send(crew, offlineUploadPath, replacement, 404);
                await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE UploadSessions SET FailureCode='multipart_restart_required' WHERE Id={oldUpload}");
                var oldParts = await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, $"/api/v1/uploads/{oldUpload}/part-urls", partRequest), 409);
                Assert.Equal("multipart_restart_required", oldParts.GetProperty("reason").GetString());
                var originPath = root + $"/offline/origins/{pendingAssessment.OriginId}";
                var failedCapture = (await Read(crew, originPath)).GetProperty("admission").GetProperty("captures")[0];
                Assert.Equal(oldUpload, failedCapture.GetProperty("uploadId").GetGuid());
                Assert.Equal("multipart_restart_required", failedCapture.GetProperty("uploadFailureCode").GetString());
                if (decision == "PENDING_BEFORE_RESTART_REVOKED")
                {
                    db.Add(OfflineDeviceRevocation.Record(Guid.NewGuid(), state.Source.Project, state.Device.Id,
                        state.Source.Pm, workClock.Current!.Value, "Device retired before upload restart"));
                    await db.SaveChangesAsync();
                    await Send(crew, offlineUploadPath, replacement, 404);
                    Assert.Single(await db.UploadSessions.Where(row => row.FileId == originalFile).ToListAsync());
                    return;
                }
                await Send(crew, offlineUploadPath, replacement with { admissionId = Guid.NewGuid() }, 404);
                await Send(crew, offlineUploadPath, replacement with { captureOriginId = Guid.NewGuid() }, 404);
                await Send(crew, offlineUploadPath, replacement with { upload = uploadInput.upload with { targetId = Guid.NewGuid() } }, 404);
                await Send(crew, offlineUploadPath, replacement with { upload = uploadInput.upload with { checksumSha256 = new string('a', 64) } }, 404);
                await Send(crew, offlineUploadPath, replacement with { upload = uploadInput.upload with { sizeBytes = photo.Length + 1 } }, 404);

                var key = Guid.NewGuid().ToString("N");
                var parallel = await Task.WhenAll(Send(crew, offlineUploadPath, replacement, 201, key),
                    Send(crew, offlineUploadPath, replacement, 201, Guid.NewGuid().ToString("N")));
                uploadSession = parallel[0];
                Assert.NotEqual(oldUpload, uploadSession.GetProperty("id").GetGuid());
                Assert.Equal(uploadSession.GetProperty("id").GetGuid(), parallel[1].GetProperty("id").GetGuid());
                Assert.Equal(originalFile, uploadSession.GetProperty("fileId").GetGuid());
                Assert.Equal(initialExpiry, uploadSession.GetProperty("expiresAt").GetDateTimeOffset());
                Assert.Equal(uploadSession.GetProperty("id").GetGuid(),
                    (await Send(crew, offlineUploadPath, replacement, 201, key)).GetProperty("id").GetGuid());
                Assert.Equal(2, await db.UploadSessions.CountAsync(row => row.FileId == originalFile));
                if (withinWindow)
                {
                    using var reporter = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
                    await H5OfflinePositiveHttpTests.LoginAsync(reporter, reporterName);
                    var reporterUploads = "/api/v1/reporter-evidence/uploads";
                    await Wire(await H5OfflinePositiveHttpTests.PostAsync(reporter, $"{reporterUploads}/{oldUpload}/cancel", new { }), 404);
                    await Wire(await H5OfflinePositiveHttpTests.PostAsync(reporter,
                        $"{reporterUploads}/{uploadSession.GetProperty("id").GetGuid()}/cancel", new { }), 404);
                }
                var currentCapture = (await Read(crew, originPath)).GetProperty("admission").GetProperty("captures")[0];
                Assert.Equal(uploadSession.GetProperty("id").GetGuid(), currentCapture.GetProperty("uploadId").GetGuid());
                Assert.Equal(originalFile, currentCapture.GetProperty("fileId").GetGuid());
                Assert.False(currentCapture.TryGetProperty("uploadFailureCode", out _));
                var oldPath = $"/api/v1/uploads/{oldUpload}";
                var failedSession = await Read(crew, oldPath);
                Assert.Equal("FAILED", failedSession.GetProperty("status").GetString());
                await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, oldPath + "/complete", new
                { parts = new[] { new { partNumber = 1, eTag = "stale-etag" } }, checksumSha256 = checksum },
                    failedSession.GetProperty("version").GetString()), 409);
                await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, oldPath + "/cancel", new { }), 409);
                // Turning off new restarts must leave an issued attempt usable after rollback.
                if (decision == "PENDING_BEFORE")
                {
                    factory.Services.GetRequiredService<Microsoft.Extensions.Options.IOptions<
                        RoadGuardSystem.Repositories.Options.UploadSessionOptions>>().Value.OfflineMultipartRestartEnabled = false;
                    await Send(crew, offlineUploadPath, replacement, 404);
                    await Send(crew, offlineUploadPath, replacement, 201, key);
                }
            }
            var newUpload = uploadSession.GetProperty("id").GetGuid();
            var uploadPath = "/api/v1/uploads/" + newUpload;
            var urls = await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, uploadPath + "/part-urls", partRequest), 200);
            if (restart)
            {
                await using var services = factory.Services.CreateAsyncScope();
                var repository = services.ServiceProvider.GetRequiredService<IUploadRepository>();
                var storageRecovery = (IMultipartRecoveryStorage)services.ServiceProvider.GetRequiredService<IUploadObjectStorage>();
                Assert.Contains(orphanId, await storageRecovery.ListMultipartIdsAsync(originalKey));
                await repository.RecoverMultipartsAsync();
                Assert.Empty(await storageRecovery.ListMultipartIdsAsync(originalKey));
                Assert.Single(await storageRecovery.ListMultipartIdsAsync(UploadSession.ReplacementObjectKey(originalFile, newUpload)));
            }
            using var storage = new HttpClient();
            var wrongBytes = decision == "PENDING_BEFORE_RESTART_WRONG_BYTES";
            var uploadBytes = photo.ToArray();
            if (wrongBytes) uploadBytes[^8] ^= 1;
            using var bytes = new ByteArrayContent(uploadBytes);
            using var put = await storage.PutAsync(urls.GetProperty("parts")[0].GetProperty("url").GetString(), bytes);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            var session = await Read(crew, uploadPath);
            await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, uploadPath + "/complete", new
            { parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } }, checksumSha256 = checksum },
                session.GetProperty("version").GetString()), 202);
            workClock.Current = withinWindow ? state.Expiry.AddMinutes(-2) : state.Expiry.AddSeconds(1);
            await using (var services = factory.Services.CreateAsyncScope())
                await services.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
            if (wrongBytes)
            {
                Assert.Equal("FAILED", (await Read(crew, uploadPath)).GetProperty("status").GetString());
                var failed = await db.UploadSessions.AsNoTracking().SingleAsync(row => row.Id == newUpload);
                Assert.Equal("file_checksum_mismatch", failed.FailureCode);
                var replay = await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, syncPath, batch), 200);
                Assert.False(replay.GetProperty("items")[0].GetProperty("durableAcknowledgment").GetBoolean());
                return;
            }
            Assert.Equal("VERIFIED", (await Read(crew, uploadPath)).GetProperty("status").GetString());
            if (restart)
            {
                await using var services = factory.Services.CreateAsyncScope();
                var repository = services.ServiceProvider.GetRequiredService<IUploadRepository>();
                var objectStorage = services.ServiceProvider.GetRequiredService<IUploadObjectStorage>();
                var attemptKey = UploadSession.ReplacementObjectKey(originalFile, newUpload);
                await using (var attempt = await objectStorage.OpenReadAsync(attemptKey))
                    Assert.True(attempt.CanRead);
                await db.Set<RoadGuardSystem.Repositories.Models.UploadMultipartSweep>()
                    .Where(row => row.UploadSessionId == newUpload)
                    .ExecuteUpdateAsync(update => update.SetProperty(row => row.NextCheckAt, DateTimeOffset.UtcNow.AddSeconds(-1)));
                await repository.RecoverMultipartsAsync();
                await Assert.ThrowsAsync<FileStorageException>(() => objectStorage.OpenReadAsync(attemptKey));
                using var content = await pm.GetAsync($"/api/v1/files/{originalFile}/content");
                Assert.Equal(HttpStatusCode.OK, content.StatusCode);
                Assert.Equal(photo, await content.Content.ReadAsByteArrayAsync());
            }
        }
        workClock.Current = withinWindow ? state.Expiry.AddMinutes(-2) : state.Expiry.AddSeconds(1);
        var synced = (await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, syncPath, batch), 200)).GetProperty("items");
        if (withinWindow)
        {
            Assert.All(synced.EnumerateArray(), operation =>
                Assert.True(operation.GetProperty("durableAcknowledgment").GetBoolean(), operation.GetRawText()));
            var replay = (await Wire(await H5OfflinePositiveHttpTests.PostAsync(crew, syncPath, batch), 200)).GetProperty("items");
            Assert.All(replay.EnumerateArray(), operation =>
                Assert.True(operation.GetProperty("durableAcknowledgment").GetBoolean(), operation.GetRawText()));
            Assert.Single(await db.Set<RepairExecutionStart>().AsNoTracking().Where(row => row.ItemId == state.Item).ToListAsync());
            Assert.Single(await db.Set<RepairExecutionFinish>().AsNoTracking().Where(row => row.ItemId == state.Item).ToListAsync());
            return;
        }
        var startIndex = pendingAssessment is null ? 0 : 1;
        if (pendingAssessment is not null)
        {
            Assert.True(synced[0].GetProperty("durableAcknowledgment").GetBoolean(), synced[0].GetRawText());
            var binding = await db.Set<OfflineOperationBinding>().AsNoTracking().SingleAsync(x => x.OriginId == start.OriginId);
            var admission = await db.Set<OfflineOperationAdmission>().AsNoTracking().SingleAsync(x => x.BindingId == binding.Id);
            Assert.Equal(state.Expiry.AddMinutes(-2), binding.FirstServerReceivedAt);
            Assert.Equal(state.Expiry.AddMinutes(-2), admission.AdmittedAt);
            Assert.Equal(state.Expiry.AddSeconds(1), synced[startIndex].GetProperty("serverReceivedAt").GetDateTimeOffset());
            before = (await Read(pm, itemPath)).GetProperty("version").GetString();
        }
        Assert.Equal(decision == "PENDING_BEFORE_INELIGIBLE" ? "fast_track_prerequisites_not_met" : "fast_track_offline_authority_not_activated",
            synced[startIndex].GetProperty("code").GetString());
        Assert.Equal("dependency_not_committed", synced[startIndex + 1].GetProperty("code").GetString());
        Assert.False(synced[startIndex].GetProperty("durableAcknowledgment").GetBoolean());
        Assert.DoesNotContain("fastTrackExpiryOnly", synced[startIndex].GetRawText());
        Assert.False(synced[startIndex + 1].GetProperty("durableAcknowledgment").GetBoolean());
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(route)).StatusCode);
        await Send(supervisor, route, new RepairLateClaimCreateInput(start.OriginId, "late signed start"), 403);
        await Send(pm, route, new RepairLateClaimCreateInput(start.OriginId, "late signed start"), 403);
        await Send(crew, route, new { startOriginId = start.OriginId, explanation = "Reject unknown bypass field", force = true }, 400);
        await Send(crew, route, new RepairLateClaimCreateInput(Guid.NewGuid(), "no retained source"), 409, code: "late_claim_source_invalid");
        var create = new RepairLateClaimCreateInput(start.OriginId, "Declare completed work; original UTC cannot be established");
        if (decision is "PENDING_BEFORE_INELIGIBLE" or "PENDING_BEFORE_POLICY_REVOKED" or "PENDING_BEFORE_DEVICE_REVOKED")
        {
            if (decision == "PENDING_BEFORE_POLICY_REVOKED")
            {
                var binding = await db.Set<RepairFieldTaskBinding>().SingleAsync(x => x.ItemId == state.Item);
                var policy = await db.Set<RepairPolicyRevision>().Include(x => x.Revocations)
                    .SingleAsync(x => x.Id == binding.PolicyRevisionId);
                policy.Revoke(Guid.NewGuid(), state.Source.Pm, UserRoleCode.ProjectManager, "Policy revoked after replay", workClock.Current.Value);
                await db.SaveChangesAsync();
            }
            if (decision == "PENDING_BEFORE_DEVICE_REVOKED")
            {
                db.Add(OfflineDeviceRevocation.Record(Guid.NewGuid(), state.Source.Project, state.Device.Id,
                    state.Source.Pm, workClock.Current.Value, "Device retired after replay"));
                await db.SaveChangesAsync();
            }
            await Send(crew, route, create, 409, code: "late_claim_source_invalid");
            Assert.False(await db.Set<RepairLateClaim>().AnyAsync(x => x.ItemId == state.Item));
            Assert.False(await db.Set<RepairExecutionStart>().AnyAsync(x => x.ItemId == state.Item));
            return;
        }
        var createKey = Guid.NewGuid().ToString();
        var draft = await Send(crew, route, create, 201, createKey);
        var id = draft.GetProperty("id").GetGuid(); var claimPath = route + "/" + id;
        var version = draft.GetProperty("version").GetString()!;
        Assert.Equal("DRAFT", draft.GetProperty("state").GetString());
        Assert.Equal(draft.GetRawText(), (await Send(crew, route, create, 200, createKey)).GetRawText());
        await Send(crew, route, create with { Explanation = "different" }, 409, createKey, code: "idempotency_key_reused");
        await Send(crew, route, create, 409, code: "late_claim_exists");
        Assert.Single((await Read(crew, route + "?limit=1&state=DRAFT")).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.BadRequest, (await crew.GetAsync(route + "?state=INVALID")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await crew.GetAsync(route + "?afterId=" + Guid.NewGuid())).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await crew.GetAsync(route.Replace(state.First.TaskId.ToString(), Guid.NewGuid().ToString()))).StatusCode);
        var incomplete = new RepairLateClaimSubmitInput(null, false, "Need source and AFTER supplement", []);
        await Send(crew, claimPath + "/submissions", incomplete, 428);
        await Send(crew, claimPath + "/submissions", incomplete, 400, etag: "W/\"" + version + "\"");
        await Send(crew, claimPath + "/submissions", incomplete, 409, etag: "\"" + Convert.ToBase64String(new byte[8]) + "\"", code: "concurrency_conflict");
        var submitted = await Send(crew, claimPath + "/submissions", incomplete, 201, etag: "\"" + version + "\"");
        version = submitted.GetProperty("version").GetString()!;
        var accept = new RepairLateClaimDecisionInput("ACCEPT_RESULT", "Review result only, never approve past execution", true, true, true);
        await Send(pm, claimPath + "/decisions", accept, 409, etag: "\"" + version + "\"", code: "late_claim_sources_incomplete");
        var supplemented = await Send(pm, claimPath + "/decisions", new RepairLateClaimDecisionInput("REQUEST_SUPPLEMENT", "Provide retained signed finish and verified AFTER"),
            201, etag: "\"" + version + "\"");
        Assert.Equal("SUPPLEMENT_REQUIRED", supplemented.GetProperty("state").GetString());
        version = supplemented.GetProperty("version").GetString()!;
        var after = await upload(state.Source.Project, state.First.TaskId, state.Source.Crew, "AFTER", "image/jpeg");
        var complete = new RepairLateClaimSubmitInput(endId, true, "Source declaration and actual verified AFTER ready",
            [new(after.Id, after.Checksum, pendingAssessment is null ? DateTimeOffset.UtcNow : workClock.Current.Value)]);
        await Send(crew, claimPath + "/submissions", complete with { FinishOriginId = Guid.NewGuid() }, 409, etag: "\"" + version + "\"", code: "late_claim_source_invalid");
        var ready = await Send(crew, claimPath + "/submissions", complete, 201, etag: "\"" + version + "\"");
        Assert.Empty(ready.GetProperty("history")[3].GetProperty("missingReasons").EnumerateArray());
        version = ready.GetProperty("version").GetString()!;
        using var web = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(pmName));
        var csrf = web.DefaultRequestHeaders.GetValues("X-CSRF-TOKEN").Single();
        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await Read(web, claimPath);
        web.DefaultRequestHeaders.Authorization = new("Bearer", "invalid");
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.GetAsync(claimPath)).StatusCode);
        web.DefaultRequestHeaders.Authorization = null;
        await Send(web, claimPath + "/decisions", accept, 403, etag: "\"" + version + "\"");
        web.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "bad");
        await Send(web, claimPath + "/decisions", accept, 403, etag: "\"" + version + "\"");
        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN"); web.DefaultRequestHeaders.Add("X-CSRF-TOKEN", csrf);
        await Read(web, claimPath);
        await Send(crew, claimPath + "/decisions", accept, 403, etag: "\"" + version + "\"");
        await Send(pm, claimPath + "/decisions", accept with { NoRetroactiveAuthorityAcknowledged = false }, 400, etag: "\"" + version + "\"");
        var command = decision == "REJECT" ? new("REJECT", "Do not accept the declared result") : accept;
        var decisionKey = Guid.NewGuid().ToString();
        var race = await Task.WhenAll(Request(web, claimPath + "/decisions", command, decisionKey, "\"" + version + "\""),
            Request(pm, claimPath + "/decisions", command, Guid.NewGuid().ToString(), "\"" + version + "\""));
        Assert.Single(race.Where(x => x.StatusCode == HttpStatusCode.Created));
        Assert.Single(race.Where(x => x.StatusCode == HttpStatusCode.Conflict));
        var committed = await Wire(race.Single(x => x.StatusCode == HttpStatusCode.Created), 201);
        // Replay the key of whichever contender committed; both share the exact command and version.
        var committedKey = race[0].StatusCode == HttpStatusCode.Created ? decisionKey : race[1].RequestMessage!.Headers.GetValues("Idempotency-Key").Single();
        Assert.Equal(committed.GetRawText(), (await Send(pm, claimPath + "/decisions", command, 200, committedKey, "\"" + version + "\"")).GetRawText());
        foreach (var response in race) response.Dispose();
        Assert.Equal(decision == "REJECT" ? "REJECTED" : "ACCEPTED_RESULT_ONLY", committed.GetProperty("state").GetString());
        foreach (var flag in new[] { "originalTimeVerified", "executionAuthorizationCreated", "formalRepairResolved" })
        {
            Assert.False(committed.GetProperty(flag).GetBoolean());
            Assert.All(committed.GetProperty("history").EnumerateArray(), x => Assert.False(x.GetProperty(flag).GetBoolean()));
        }
        Assert.Equal(5, committed.GetProperty("history").GetArrayLength());
        Assert.Equal(before, (await Read(pm, itemPath)).GetProperty("version").GetString());
        Assert.Equal(0, await db.Set<RepairExecutionStart>().CountAsync(x => x.ItemId == state.Item));
        Assert.Equal(0, await db.Set<RepairExecutionFinish>().CountAsync(x => x.ItemId == state.Item));
        Assert.Equal(0, await db.Set<RepairAttempt>().CountAsync(x => x.ItemId == state.Item));
        Assert.Equal(0, await db.Set<RepairAttemptReview>().CountAsync(x => x.ItemId == state.Item));
        Assert.Equal(5, await db.AuditLogs.CountAsync(x => x.EntityId == id && x.EventType.StartsWith("repair_late_claim_")));
        var acknowledged = await db.Set<OfflineOperationResult>().AsNoTracking()
            .Where(x => x.ProjectId == state.Source.Project && x.DurableAck).Select(x => x.OriginId).ToArrayAsync();
        Assert.Equal(pendingAssessment is null ? [] : new[] { pendingAssessment.OriginId }, acknowledged);
        Assert.False(db.Database.HasPendingModelChanges());
        var immutable = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.RepairLateClaimEntries SET Reason='rewrite' WHERE ClaimId={id}"));
        Assert.Equal(51184, immutable.Number);
        var removal = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"DELETE dbo.RepairLateClaimEntries WHERE ClaimId={id}"));
        Assert.True(removal.Number is 51184 or 547);
        var downgrade = await Assert.ThrowsAsync<SqlException>(() => db.GetService<IMigrator>().MigrateAsync("20261206200357_CrewFieldDiscovery"));
        Assert.Equal(51186, downgrade.Number);
        Assert.Equal(committed.GetRawText(), (await Read(pm, claimPath)).GetRawText());
        await db.ProjectMembers.Where(x => x.ProjectId == state.Source.Project && x.UserId == state.Source.Pm)
            .ExecuteUpdateAsync(x => x.SetProperty(v => v.Status, ProjectMemberStatus.Ended));
        await Send(pm, claimPath + "/decisions", command, 403, committedKey, "\"" + version + "\"");
        output.WriteLine("Late claim: actual SQL/MinIO and HTTP TestServer; disposition is separate, no retroactive START, formal resolution or UTC verification.");

        async Task<JsonElement> Send(HttpClient client, string path, object body, int expected, string? key = null, string? etag = null, string? code = null)
        {
            using var response = await Request(client, path, body, key ?? Guid.NewGuid().ToString(), etag);
            var value = await Wire(response, expected);
            if (code is not null) Assert.Equal(code, value.GetProperty("code").GetString());
            return value;
        }
        static Task<HttpResponseMessage> Request(HttpClient client, string path, object body, string key, string? etag)
        {
            var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", key);
            if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
            return client.SendAsync(request);
        }
    }
}
