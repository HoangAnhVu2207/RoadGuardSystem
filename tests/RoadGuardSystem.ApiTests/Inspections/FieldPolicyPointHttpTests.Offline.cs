using Microsoft.Extensions.Configuration;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Messaging;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Messaging;
using RoadGuardSystem.TestFixtures;
using Xunit;

using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    [Theory]
    [InlineData("valid")]
    [InlineData("single-batch")]
    [InlineData("handover")]
    [InlineData("referral")]
    [InlineData("late-start")]
    [InlineData("late-finish")]
    public async Task SignedPolicyPointUsesPinnedAuthorityRealCapturesAndDurableReceipts(string scenario)
    {
        await using var storage = await OwnedWebMinio.StartAsync(createBucket: true);
        var clock = new PointClock();
        using var errors = new PointErrorLog();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, loggerProvider: errors,
            configureTestServices: services =>
            {
                storage.Configure(services); services.AddSingleton<TimeProvider>(clock);
                services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>("Bearer", options =>
                    options.TokenValidationParameters.LifetimeValidator = (notBefore, expires, _, parameters) =>
                    {
                        var utc = clock.GetUtcNow().UtcDateTime;
                        return expires.HasValue && (!notBefore.HasValue || notBefore <= expires) &&
                            (!notBefore.HasValue || notBefore <= utc + parameters.ClockSkew) && expires >= utc - parameters.ClockSkew;
                    });
            }, allowExternalStorage: true);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var old = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = old.Keys;
        using var pm = await Login(factory, source.Pm); using var crew = await Login(factory, source.Crew);
        using var sup = await Login(factory, source.Supervisor);
        factory.Services.GetRequiredService<IConfiguration>()["Features:FieldPointPolicyAuthorityEnabled"] = "true";
        await FinishPreviousRepair(db, source, old);
        // New accepted damage may reuse road coverage; never reopen the completed original Defect.
        var actualSubject = await AddPolicyBatchDefect(source);
        source = source with { Defect = actualSubject.Id };
        var prefix = $"/api/v1/projects/{source.Project}";
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        var fromMeters = 1.2m;
        var toMeters = fromMeters + .4m;
        var setId = Guid.NewGuid();
        using var published = await Post(pm, prefix + "/field-policy-sets", new
        {
            originId = setId,
            name = "Owned conditional repair policy set",
            rules = new[] { new FieldPolicySetRule(policy.Id, source.Route, segment.Id, fromMeters, toMeters, .2m, .6m) },
            effectiveFrom = DateTimeOffset.UtcNow.AddMinutes(-1),
            effectiveTo = DateTimeOffset.UtcNow.AddHours(3)
        });
        await Body(published, HttpStatusCode.Created);
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var measuredScope = new
        {
            physicalRoadId = source.Road,
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            segmentId = segment.Id,
            fromMeters,
            toMeters,
            offsetFromMeters = .2m,
            offsetToMeters = .6m
        };
        using var created = await Post(pm, prefix + "/field-inspection-tasks", new
        {
            defectId = source.Defect,
            defectVersion,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 1,
            measurementScope = JsonSerializer.Serialize(measuredScope, Json),
            assignedToUserId = source.Crew,
            dueAt = DateTimeOffset.UtcNow.AddHours(2),
            measurementExecutionMode = scenario == "referral" ? FieldPolicyPointRules.MeasureOnly : FieldPolicyPointRules.ConditionalRepair,
            policySetRevisionId = scenario == "referral" ? (Guid?)null : setId
        });
        var task = (await Body(created, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var parent = prefix + $"/field-inspection-tasks/{task}";
        using var accepted = await Post(crew, parent + "/accept", new { reason = "Owned policy test" }, created.Headers.ETag!.Tag);
        await Body(accepted, HttpStatusCode.Created);
        using var startedParent = await Post(crew, parent + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow },
            accepted.Headers.ETag!.Tag);
        await Body(startedParent, HttpStatusCode.Created);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x =>
            x.FieldInspectionTaskId == task && x.Status == FieldInspectionAssignmentStatus.Active);
        using var mobile = factory.CreateClient(new() { BaseAddress = new("https://localhost"), HandleCookies = false });
        var userName = await db.Users.Where(x => x.Id == source.Crew).Select(x => x.UserName).SingleAsync();
        await RoadGuardSystem.ApiTests.Offline.H5OfflinePositiveHttpTests.LoginAsync(mobile, userName!);
        var offline = prefix + "/offline";
        var device = Guid.NewGuid();
        using var deviceKeys = OfflineDeviceKeys.Generate(source.Crew, device.ToString("D"));
        using var registered = await Post(mobile, offline + "/devices", new OfflineDeviceRegisterInput(device,
            deviceKeys.PublicKeys.EncryptionPublicKey, deviceKeys.PublicKeys.SigningPublicKey));
        var registration = (await Body(registered, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var pointId = Guid.NewGuid(); var pointPath = prefix + $"/field-repair-points/{pointId}";
        var originalTaskCount = await db.FieldInspectionTasks.CountAsync();
        var combined = scenario is "single-batch" or "handover";
        using var importer = factory.CreateClient(new() { BaseAddress = new("https://localhost"), HandleCookies = false });
        var recipientDevice = Guid.NewGuid();
        using var recipientKeys = OfflineDeviceKeys.Generate(source.Pm, recipientDevice.ToString("D"));
        var recipientRegistration = Guid.Empty;
        if (scenario == "handover")
        {
            var pmUserName = await db.Users.Where(x => x.Id == source.Pm).Select(x => x.UserName).SingleAsync();
            await RoadGuardSystem.ApiTests.Offline.H5OfflinePositiveHttpTests.LoginAsync(importer, pmUserName!);
            using var recipientRegistered = await Post(importer, offline + "/devices", new OfflineDeviceRegisterInput(recipientDevice,
                recipientKeys.PublicKeys.EncryptionPublicKey, recipientKeys.PublicKeys.SigningPublicKey));
            recipientRegistration = (await Body(recipientRegistered, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        }
        var uploadActor = scenario == "handover" ? importer : mobile;
        var originals = new Dictionary<Guid, byte[]>();
        var declarations = new Dictionary<Guid, OfflineFieldPointCapture>();
        var queued = new List<OfflineOperationInput>();
        JsonElement? preparedSnapshot = null;
        OfflineFieldPointCapture Capture(string purpose, byte marker)
        {
            byte[] bytes = [255, 216, 255, marker, 255, 217]; var id = Guid.NewGuid(); originals.Add(id, bytes);
            var declaration = new OfflineFieldPointCapture(id, purpose, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), "image/jpeg", bytes.Length, clock.GetUtcNow());
            declarations.Add(id, declaration); return declaration;
        }
        async Task<JsonElement> Sync(string action, Guid origin, object body, OfflineFieldPointCapture[] captures, DateTimeOffset? occurred = null)
        {
            if (!combined || preparedSnapshot is null)
            {
                using var prepared = await Post(mobile, offline + "/snapshots", new OfflineSnapshotInput(registration, task, PrepareFieldPolicyPoints: true));
                preparedSnapshot = await Body(prepared, HttpStatusCode.Created);
            }
            var snapshot = preparedSnapshot.Value;
            var payload = new OfflineFieldPointPayload(pointId, action, JsonSerializer.SerializeToElement(body, Json), captures, occurred);
            var operation = new OfflineOperationInput(4, origin, origin, OfflineFieldPolicyPointProtocol.Kind(action), source.Crew, device,
                snapshot.GetProperty("id").GetGuid(), task, assignment.Id, snapshot.GetProperty("taskVersion").GetString()!,
                OfflineFieldPolicyPointProtocol.CoreHash(task, assignment.Id, source.Crew, payload), [], null, Point: payload);
            if (combined && queued.Count > 0) operation = operation with { Dependencies = [queued[^1].OriginId] };
            queued.Add(operation);
            if (combined && action is not ("submit" or "normal-referral")) return default;
            var operations = combined ? queued.ToArray() : [operation];
            var batch = Guid.NewGuid();
            var signature = OfflinePackageAuthentication.SignClaim(OfflineWorkflowEngine.CanonicalManifest(source.Project, batch, registration,
                operations.Select(OfflineWorkflowEngine.Describe).ToArray()), deviceKeys);
            var input = new OfflineSignedBatchInput(batch, registration, operations, signature);
            OfflinePackageImportInput? importInput = null;
            if (scenario == "handover")
            {
                var attached = OfflineWorkflowEngine.CanonicalAttachedPayload(batch, registration, operations, signature);
                var payloadHash = Convert.ToHexString(SHA256.HashData(attached)).ToLowerInvariant();
                var package = Guid.NewGuid();
                var header = OfflinePackageHeader.Create(package, source.Project, source.Crew, device.ToString("D"),
                    operations.Select(x => x.OriginId).ToArray(), payloadHash);
                var encrypted = OfflineHandoverCrypto.Seal(header, attached, deviceKeys, [recipientKeys.PublicKeys]);
                using var exported = await Post(mobile, offline + "/packages/export", new OfflinePackageExportInput(
                    H5EncryptedPackageDto.FromDomain(encrypted), new(batch, registration, operations.Select(OfflineWorkflowEngine.Describe).ToArray(), signature)));
                await Body(exported, HttpStatusCode.Created);
                using var grantedImport = await Post(sup, offline + "/grants", new OfflineHandoverGrantInput(package,
                    recipientRegistration, operations.Select(x => new OfflineGrantItemScope(x.OriginId, x.Kind, x.CorePayloadHash,
                        OfflineWorkflowEngine.EnvelopeHash(x), x.TaskId, x.AssignmentId, x.SnapshotId, PointResourceId: pointId)).ToArray(),
                    "Recover signed point evidence as the actual PM importer"));
                var grantId = (await Body(grantedImport, HttpStatusCode.Created)).GetProperty("id").GetGuid();
                var importBatch = Guid.NewGuid();
                var endorsement = OfflinePackageAuthentication.SignClaim(OfflineRecipientEndorsement.CanonicalClaim(new(
                    source.Project, package, grantId, importBatch, recipientRegistration, payloadHash)), recipientKeys);
                importInput = new(importBatch, package, grantId, recipientRegistration, operations, signature, endorsement);
            }
            if (scenario == "late-start" && action == "start" || scenario == "late-finish" && action == "finish")
            {
                clock.Advanced = clock.GetUtcNow().AddHours(3);
                await RoadGuardSystem.ApiTests.Offline.H5OfflinePositiveHttpTests.LoginAsync(mobile, userName!);
            }
            async Task<JsonElement> Send()
            {
                using var response = importInput is null ? await Post(mobile, offline + "/sync", input)
                    : await Post(importer, offline + "/import", importInput);
                Assert.True(response.StatusCode != HttpStatusCode.InternalServerError, errors.Failure);
                return await Body(response, HttpStatusCode.OK);
            }
            var response = await Send();
            JsonElement Last(JsonElement result) { var items = result.GetProperty("items"); return items[items.GetArrayLength() - 1]; }
            var item = Last(response);
            if (scenario == "late-start" && action == "start")
            {
                Assert.False(item.GetProperty("durableAcknowledgment").GetBoolean());
                Assert.Contains(item.GetProperty("code").GetString(), new[] { "point_admission_denied", "POINT_ORIGINAL_WINDOW_NOT_ACTIVE", "POINT_PARENT_UNAVAILABLE" });
                Assert.False(await db.Set<FieldPolicyPointEntry>().AnyAsync(x => x.PointId == pointId && x.Kind == "START"));
                return item;
            }
            for (var attempt = 0; !item.GetProperty("durableAcknowledgment").GetBoolean() && attempt <= operations.Length; attempt++)
            {
                var admission = response.GetProperty("items").EnumerateArray().Where(x =>
                    x.TryGetProperty("admission", out var current) && current.ValueKind == JsonValueKind.Object &&
                    current.GetProperty("captures").EnumerateArray().Any(c => c.GetProperty("uploadStatus").GetString() == "NOT_CREATED"))
                    .Select(x => x.GetProperty("admission")).FirstOrDefault();
                if (admission.ValueKind != JsonValueKind.Object) break;
                foreach (var capture in admission.GetProperty("captures").EnumerateArray())
                {
                    if (capture.TryGetProperty("fileId", out var mapped) && mapped.ValueKind == JsonValueKind.String) continue;
                    var id = capture.GetProperty("captureOriginId").GetGuid();
                    var declaration = declarations[id]; var bytes = originals[id];
                    using var created = await Post(uploadActor, "/api/v1/offline/uploads", new
                    {
                        admissionId = admission.GetProperty("id").GetGuid(),
                        captureOriginId = id,
                        upload = new
                        {
                            purpose = declaration.Purpose,
                            projectId = source.Project,
                            targetId = task,
                            fileName = "signed-point.jpg",
                            mediaType = declaration.MediaType,
                            sizeBytes = bytes.Length,
                            checksumSha256 = declaration.ChecksumSha256
                        }
                    });
                    var upload = await Body(created, HttpStatusCode.Created); var uploadId = upload.GetProperty("id").GetGuid();
                    using var urls = await Post(uploadActor, $"/api/v1/uploads/{uploadId}/part-urls", new { partNumbers = new[] { 1 } });
                    var url = (await Body(urls, HttpStatusCode.OK)).GetProperty("parts")[0].GetProperty("url").GetString();
                    using var client = new HttpClient(); using var data = new ByteArrayContent(bytes);
                    using var put = await client.PutAsync(url, data); Assert.Equal(HttpStatusCode.OK, put.StatusCode);
                    using var session = await uploadActor.GetAsync($"/api/v1/uploads/{uploadId}");
                    var sessionBody = await Body(session, HttpStatusCode.OK);
                    using var complete = await Post(uploadActor, $"/api/v1/uploads/{uploadId}/complete", new
                    {
                        checksumSha256 = declaration.ChecksumSha256,
                        parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } }
                    }, Quote(sessionBody.GetProperty("version").GetString()!));
                    await Body(complete, HttpStatusCode.Accepted);
                    await using var services = factory.Services.CreateAsyncScope();
                    await services.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
                    using var verified = await uploadActor.GetAsync($"/api/v1/uploads/{uploadId}");
                    Assert.Equal("VERIFIED", (await Body(verified, HttpStatusCode.OK)).GetProperty("status").GetString());
                }
                response = await Send(); item = Last(response);
            }
            Assert.True(item.GetProperty("durableAcknowledgment").GetBoolean(), "Point action " + action + ": " +
                (item.TryGetProperty("code", out var code) ? code.GetString() : item.GetProperty("state").GetString()) +
                "; results=" + string.Join(",", response.GetProperty("items").EnumerateArray().Select(x => x.TryGetProperty("code", out var value) ? value.GetString() : x.GetProperty("state").GetString())));
            var repeated = await Send(); Assert.True(Last(repeated).GetProperty("durableAcknowledgment").GetBoolean());
            Assert.All(repeated.GetProperty("items").EnumerateArray(), x => Assert.True(x.GetProperty("durableAcknowledgment").GetBoolean()));
            return item;
        }
        await Sync("record", pointId, new
        {
            clientObservationId = pointId,
            assignmentId = assignment.Id,
            flowVersion = 3,
            subjectKind = FieldPolicyPointRules.AssignedDefect
        }, []);
        var before = Enumerable.Range(1, 3).Select(i => Capture("BEFORE", (byte)i)).ToArray();
        var measured = Enumerable.Range(11, 3).Select(i => Capture("MEASUREMENT", (byte)i)).ToArray();
        var facts = new FieldPolicyAssessmentFacts(defect.DefectTypeCode, DefectSeverity.Low, clock.GetUtcNow(),
            new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.Id,
                ObservedRouteVersionId: source.Route, ObservedChainageMeters: (double)(fromMeters + .2m)),
            new(source.Road, source.Route, source.Set, null, null, fromMeters, toMeters, .2m, .6m),
            [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "on road", "depth gauge", "measurement", "FIELD")],
            new() { ["DANGER"] = false }, policy.ChecklistVersion);
        var assessmentOrigin = Guid.NewGuid();
        await Sync("assess", assessmentOrigin, new FieldPointAssessmentRequest(assessmentOrigin, null, [], facts), before.Concat(measured).ToArray());
        if (scenario == "referral")
        {
            using var current = await mobile.GetAsync(pointPath);
            var view = await Body(current, HttpStatusCode.OK);
            var subject = view.GetProperty("subjectVersion").Deserialize<FieldPolicySubjectVersion>(Json)!;
            var photos = view.GetProperty("measurement").GetProperty("photos").Deserialize<FieldPointPhotoInput[]>(Json)!;
            photos[0] = photos[0] with { CaptureOriginId = Guid.NewGuid() };
            using var rebound = await Post(crew, pointPath + "/assessments",
                new FieldPointAssessmentRequest(Guid.NewGuid(), null, photos, facts), current.Headers.ETag!.Tag);
            Assert.Equal("evidence_scope_mismatch", (await Body(rebound, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            var referralOrigin = Guid.NewGuid();
            await Sync("normal-referral", referralOrigin, new FieldPolicyNormalReferralInput(referralOrigin, assessmentOrigin, subject), []);
            Assert.Single(await db.Set<FieldPolicyNormalReferral>().Where(x => x.PointId == pointId).ToArrayAsync());
            Assert.Null((await db.Set<FieldPolicyPointExecution>().AsNoTracking().SingleAsync(x => x.Id == pointId)).StartOriginId);
            return;
        }
        var startOrigin = Guid.NewGuid(); var claimedStart = clock.GetUtcNow();
        await Sync("start", startOrigin, new FieldPointExecutionInput(startOrigin, assessmentOrigin), [], claimedStart);
        if (scenario == "late-start") return;
        var finishOrigin = Guid.NewGuid(); var claimedFinish = clock.GetUtcNow();
        await Sync("finish", finishOrigin, new FieldPointExecutionInput(finishOrigin, startOrigin), [], claimedFinish);
        var after = Enumerable.Range(21, 3).Select(i => Capture("AFTER", (byte)i)).ToArray();
        var submitOrigin = Guid.NewGuid();
        await Sync("submit", submitOrigin, new FieldPointResultInput(submitOrigin, assessmentOrigin, startOrigin, finishOrigin, []), after);
        using var currentPoint = await mobile.GetAsync(pointPath);
        var detail = await Body(currentPoint, HttpStatusCode.OK);
        Assert.Equal("OFFLINE_UNCERTAIN", detail.GetProperty("executionTimeBasis").GetString());
        Assert.Equal(claimedStart, detail.GetProperty("claimedStartedAt").GetDateTimeOffset());
        using var missingBasis = await Post(pm, pointPath + "/reviews",
            new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Explicit original timing acknowledgement required"), currentPoint.Headers.ETag!.Tag);
        Assert.Equal("point_offline_acceptance_required", (await Body(missingBasis, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var offlineAcceptance = new FastTrackOfflineAcceptance(FastTrackOfflineAcceptance.Policy, true, true, true, true);
        if (scenario == "late-finish")
        {
            using var noException = await Post(pm, pointPath + "/reviews",
                new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Receipt outside window needs timing exception", offlineAcceptance), currentPoint.Headers.ETag!.Tag);
            Assert.Equal("point_offline_timing_exception_required", (await Body(noException, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            offlineAcceptance = new(FastTrackOfflineAcceptance.ReconciledPolicy, true, true, true, true, true);
        }
        using var reviewed = await Post(pm, pointPath + "/reviews",
            new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Actual original offline timing remains unverified",
                offlineAcceptance), currentPoint.Headers.ETag!.Tag);
        var reviewBody = await Body(reviewed, HttpStatusCode.Created);
        using var confirmed = await Post(pm, pointPath + "/final-confirmation",
            new FieldPointFinalInput(Guid.NewGuid(), reviewBody.GetProperty("entryId").GetGuid(), "Accept actual evidence and explicit timing basis"), reviewed.Headers.ETag!.Tag);
        await Body(confirmed, HttpStatusCode.Created);
        Assert.Equal("CONFIRMED", (await db.Set<FieldPolicyPointExecution>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
        Assert.Equal(originalTaskCount, await db.FieldInspectionTasks.CountAsync());
        Assert.False(await db.Set<FieldDiscovery>().AnyAsync(x => x.Id == pointId));
        Assert.False(await db.Set<FieldDiscoveryGrant>().AnyAsync(x => x.ParentTaskId == task));
        var captures = await db.Set<OfflineEvidenceCaptureReference>().AsNoTracking().Where(x => x.ProjectId == source.Project).ToArrayAsync();
        Assert.Equal(9, captures.Length);
        Assert.All(captures, x => Assert.Equal(source.Crew, x.OriginalActorId));
        if (scenario == "handover") Assert.All(captures, x => Assert.Equal(source.Pm, x.ActualUploaderId));
    }
}
