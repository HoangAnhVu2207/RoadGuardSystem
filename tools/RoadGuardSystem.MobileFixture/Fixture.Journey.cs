using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Services.Offline;

namespace RoadGuardSystem.MobileFixture;

internal sealed partial class Fixture
{
    // Separate owned case sets: never consume a prepared Android case or replace committed events.
    private async Task JourneyAsync(string caseSet)
    {
        foreach (var fullSigned in new[] { false, true })
        {
            var name = caseSet + (fullSigned ? ":full-signed" : ":hybrid");
            if (journal.Smoke.ContainsKey(name)) continue;
            if (!journal.Sets.TryGetValue(name, out var prepared))
            {
                prepared = JsonSerializer.SerializeToElement(new[] { await PrepareCaseAsync(name, "FAST_TRACK") }, Json);
                journal.Sets.Add(name, prepared);
                await SaveAsync();
            }
            var row = prepared[0];
            var item = row.GetProperty("itemId").GetGuid(); var task = row.GetProperty("taskId").GetGuid();
            var itemPath = root + $"/repair-packages/{row.GetProperty("packageId").GetGuid()}/items/{item}";
            var execution = itemPath + $"/tasks/{task}";
            var taskPath = root + $"/field-inspection-tasks/{task}";
            var keyPath = "/progress/" + Id(name).ToString("N") + ".keys.private.json";
            if (!File.Exists(keyPath))
            {
                using var signing = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                using var encryption = ECDiffieHellman.Create(ECCurve.NamedCurves.nistP256);
                await File.WriteAllTextAsync(keyPath, JsonSerializer.Serialize(new
                {
                    owner,
                    signingPrivate = Convert.ToBase64String(signing.ExportPkcs8PrivateKey()),
                    encryptionPublic = Convert.ToBase64String(encryption.ExportSubjectPublicKeyInfo())
                }, Json));
                if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(keyPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            }
            using var keyFile = JsonDocument.Parse(await File.ReadAllTextAsync(keyPath));
            Require(keyFile.RootElement.GetProperty("owner").GetString() == owner, "Journey key ownership differs.");
            using var key = ECDsa.Create(); key.ImportPkcs8PrivateKey(Convert.FromBase64String(keyFile.RootElement.GetProperty("signingPrivate").GetString()!), out _);
            var deviceId = Id(name + ":device-id");
            var registration = await OnceAsync("crew-a", name + ":device", root + "/offline/devices", new OfflineDeviceRegisterInput(deviceId,
                keyFile.RootElement.GetProperty("encryptionPublic").GetString()!, Convert.ToBase64String(key.ExportSubjectPublicKeyInfo())));
            var registrationId = registration.Body.GetProperty("id").GetGuid();
            var originalAssessment = await db.Set<RepairMeasurementAssessment>().AsNoTracking().SingleAsync(x => x.Id == row.GetProperty("assessmentId").GetGuid());
            var assessmentId = Id(name + ":signed-assessment-origin");
            var assessment = JsonSerializer.Deserialize<RepairMeasurementAssessmentInput>(originalAssessment.PayloadJson, Json)! with { OriginId = assessmentId, DeviceId = deviceId };
            await Sync("assessment", assessmentId, "REPAIR_ASSESSMENT", new(item, "assessment", Assessment: assessment),
                RepairCoreHash.Assessment(task, item, Actor("crew-a").Id, assessment));
            var startOrigin = Id(name + ":start-origin");
            var start = new RepairExecutionStartInput(startOrigin, row.GetProperty("firstStartOriginId").GetGuid(), DateTimeOffset.UtcNow, assessmentId, deviceId);
            Guid startId;
            if (fullSigned)
            {
                await Sync("start", startOrigin, "REPAIR_EXECUTION_START", new(item, "execution-start", Start: start), RepairCoreHash.ExecutionStart(task, item, Actor("crew-a").Id, start));
                startId = startOrigin;
            }
            else startId = (await OnceAsync("crew-a", name + ":start", execution + "/execution-start", start, await ItemETag())).Body.GetProperty("id").GetGuid();
            var finishOrigin = Id(name + ":finish-origin");
            var finish = new RepairExecutionFinishInput(finishOrigin, startId, DateTimeOffset.UtcNow, deviceId);
            Guid finishId;
            if (fullSigned)
            {
                await Sync("finish", finishOrigin, "REPAIR_EXECUTION_FINISH", new(item, "execution-finish", Finish: finish), RepairCoreHash.ExecutionFinish(task, item, Actor("crew-a").Id, finish));
                finishId = finishOrigin;
            }
            else finishId = (await OnceAsync("crew-a", name + ":finish", execution + "/execution-finish", finish, await ItemETag())).Body.GetProperty("id").GetGuid();
            var afterId = await UploadAsync("crew-a", name + ":after", "AFTER", task);
            var after = await db.Files.AsNoTracking().SingleAsync(x => x.Id == afterId);
            var currentTask = await SendAsync("crew-a", taskPath);
            var submitted = await OnceAsync("crew-a", name + ":submission", taskPath + "/submissions", new
            {
                originId = Id(name + ":submission-origin"),
                startOriginId = row.GetProperty("firstStartOriginId").GetGuid(),
                captureType = "REPAIR_CLAIM",
                repaired = true,
                measurements = new[] { new { sampleId = "depth", type = "DepressionDepth", value = 0, state = "KNOWN", dimension = "LENGTH", unit = "mm", locationReason = "owned fixture", instrument = "gauge", method = "measurement" } },
                evidence = new[] { new { captureOriginId = Id(name + ":after-capture"), fileId = after.Id, purpose = "AFTER", checksumSha256 = after.Checksum, mediaType = after.MimeType, capturedAt = DateTimeOffset.UtcNow, attemptChecklist = "POST_REPAIR_CAPTURE" } },
                locationProof = new { kind = "POSITION_CHECKLIST", checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", observedRouteVersionId = route, observedChainageMeters = 1 }
            }, currentTask.ETag);
            await OnceAsync("crew-a", name + ":intake", execution + "/attempts",
                new RepairAttemptSubmitInput(submitted.Body.GetProperty("id").GetGuid(), submitted.Body.GetProperty("contentHash").GetString()!, finishId), await ItemETag());
            var read = await SendAsync("crew-a", taskPath);
            var time = read.Body.GetProperty("repairContext").GetProperty("executionTime");
            Require(time.GetProperty("fastTrack").GetProperty("timeReadiness").GetString() == (fullSigned ? "INCOMPLETE" : "TIME_SOURCES_ESTABLISHED"), "Unexpected time-only readiness.");
            var reviewBody = new RepairAttemptReviewInput(submitted.Body.GetProperty("id").GetGuid(), "ACCEPT", "Owned HTTP journey review of current evidence");
            var review = await OnceAsync("pm-a", name + ":review", execution + "/attempts/reviews", reviewBody, await ItemETag(), fullSigned ? 409 : 201);
            if (fullSigned) Require(review.Body.GetProperty("code").GetString() == "repair_review_source_insufficient", "Full signed must retain time guard.");
            var replayStep = journal.Steps[name + ":review"];
            var replay = await SendAsync("pm-a", replayStep.Path, replayStep.Input, replayStep.Key, replayStep.Version, fullSigned ? 409 : 200);
            Require(fullSigned || replay.Body.GetProperty("reviewId").GetGuid() == review.Body.GetProperty("reviewId").GetGuid(), "Review replay changed identity.");
            if (fullSigned)
            {
                var eligibility = (await SendAsync("crew-a", taskPath)).Body.GetProperty("repairContext").GetProperty("executionTime").GetProperty("fastTrack").GetProperty("offlineReview");
                Require(eligibility.GetProperty("eligible").GetBoolean(), "Signed evidence review unavailable; inspect exact current missingReasons.");
                reviewBody = reviewBody with { FastTrackOfflineAcceptance = new(FastTrackOfflineAcceptance.Policy, true, true, true, true) };
                review = await OnceAsync("pm-a", name + ":evidence-review", execution + "/attempts/reviews", reviewBody, await ItemETag());
                var receipt = journal.Steps[name + ":evidence-review"];
                var acceptedReplay = await SendAsync("pm-a", receipt.Path, receipt.Input, receipt.Key, receipt.Version, 200);
                Require(acceptedReplay.Body.GetProperty("reviewId").GetGuid() == review.Body.GetProperty("reviewId").GetGuid(), "Signed evidence review replay differs.");
                var currentTime = (await SendAsync("crew-a", taskPath)).Body.GetProperty("repairContext").GetProperty("executionTime");
                var decision = currentTime.GetProperty("fastTrack").GetProperty("offlineReview").GetProperty("currentDecision");
                Require(!decision.GetProperty("originalTimeVerified").GetBoolean() && decision.GetProperty("executionTimeCompliance").GetString() == "NOT_VERIFIED", "Evidence review must not attest original time.");
                time = currentTime;
            }
            var final = await SendAsync("pm-a", itemPath);
            Require(final.Body.GetProperty("state").GetString() == "Reviewed", "Journey final state differs.");
            if (routeSegmentMode)
            {
                await OnceAsync("pm-a", name + ":pm-final-confirmation", itemPath + "/final-confirmation",
                    new { reason = "PM final confirmation of the owned FastTrack evidence review" }, final.ETag);
                final = await SendAsync("pm-a", itemPath);
                Require(final.Body.GetProperty("state").GetString() == "Confirmed", "PM FastTrack final confirmation did not commit.");
            }
            journal.Smoke.Add(name, JsonSerializer.SerializeToElement(new { taskId = task, itemId = item, workflow = fullSigned ? "FULL_SIGNED_EVIDENCE_ACCEPTED_TIME_UNVERIFIED" : "HYBRID_ACCEPTED", reviewStatus = review.Status, executionTime = time, finalState = final.Body.GetProperty("state").GetString() }, Json));
            await SaveAsync();

            async Task<string?> ItemETag() => (await SendAsync("pm-a", itemPath)).ETag;
            async Task Sync(string label, Guid origin, string kind, OfflineRepairPayload payload, string hash)
            {
                var snapshot = await OnceAsync("crew-a", name + ":" + label + ":snapshot", root + "/offline/snapshots", new OfflineSnapshotInput(registrationId, task));
                var operation = new OfflineOperationInput(1, origin, origin, kind, Actor("crew-a").Id, deviceId,
                    snapshot.Body.GetProperty("id").GetGuid(), task, snapshot.Body.GetProperty("assignmentId").GetGuid(), snapshot.Body.GetProperty("taskVersion").GetString()!, hash, [], null, Repair: payload);
                var batch = Id(name + ":" + label + ":batch");
                var canonical = OfflineWorkflowEngine.CanonicalManifest(project, batch, registrationId, [OfflineWorkflowEngine.Describe(operation)]);
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256); digest.AppendData(Encoding.UTF8.GetBytes("roadguard.h5.direct-sync.v1\0")); digest.AppendData(canonical);
                var input = new OfflineSignedBatchInput(batch, registrationId, [operation], Convert.ToBase64String(key.SignHash(digest.GetHashAndReset(), DSASignatureFormat.IeeeP1363FixedFieldConcatenation)));
                var reply = await OnceAsync("crew-a", name + ":" + label + ":sync", root + "/offline/sync", input, expected: 200);
                Require(reply.Body.GetProperty("items")[0].GetProperty("durableAcknowledgment").GetBoolean(), "Journey signed operation did not commit; inspect private journal, do not replace origin.");
            }
        }
    }
}
