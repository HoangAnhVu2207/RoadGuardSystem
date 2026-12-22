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

public sealed partial class FieldPointExecutionHttpTests
{
    private sealed class PointErrorLog : Microsoft.Extensions.Logging.ILoggerProvider, Microsoft.Extensions.Logging.ILogger
    {
        public string Failure { get; private set; } = "Unhandled point sync failure";
        public Microsoft.Extensions.Logging.ILogger CreateLogger(string categoryName) => this;
        public void Dispose() { }
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel level) => level >= Microsoft.Extensions.Logging.LogLevel.Error;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel level, Microsoft.Extensions.Logging.EventId id,
            TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (exception is not null) Failure = exception.GetBaseException().Message + "\n" + exception.GetBaseException().StackTrace;
        }
    }

    [Theory]
    [InlineData("valid")]
    [InlineData("link-existing")]
    [InlineData("source-correction")]
    [InlineData("incident")]
    [InlineData("single-batch")]
    [InlineData("handover")]
    [InlineData("late-finish")]
    [InlineData("late-start")]
    public async Task SignedPointUsesRealCaptureAdmissionsAndIndependentPmResultReview(string scenario)
    {
        await using var storage = await OwnedWebMinio.StartAsync(createBucket: true);
        var clock = new PointClock();
        using var errors = new PointErrorLog();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, loggerProvider: errors,
            configureTestServices: services =>
            {
                storage.Configure(services); services.AddSingleton<TimeProvider>(clock);
                // The token issuer/session store use this clock too. Keep full lifetime checks on the same test timeline.
                services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>("Bearer", options =>
                    options.TokenValidationParameters.LifetimeValidator = (notBefore, expires, _, parameters) =>
                    {
                        var utc = clock.GetUtcNow().UtcDateTime;
                        return expires.HasValue && (!notBefore.HasValue || notBefore <= expires) &&
                            (!notBefore.HasValue || notBefore <= utc + parameters.ClockSkew) && expires >= utc - parameters.ClockSkew;
                    });
                // Invoke the real dispatcher below without racing its background scheduler for the same lease.
                foreach (var worker in services.Where(x => x.ServiceType == typeof(Microsoft.Extensions.Hosting.IHostedService) &&
                    x.ImplementationType == typeof(RoadGuardSystem.API.Workers.H6NotificationWorker)).ToArray()) services.Remove(worker);
            }, allowExternalStorage: true);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var old = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = old.Keys;
        using var crew = await Login(factory, source.Crew); using var pm = await Login(factory, source.Pm);
        using var sup = await Login(factory, source.Supervisor);
        var project = $"/api/v1/projects/{source.Project}";
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == source.Defect);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        using var taskCreated = await Post(pm, project + "/field-inspection-tasks", new
        {
            defectId = source.Defect,
            defectVersion,
            sourceKind = "REPORTER",
            routeVersionId = source.Route,
            segmentSetId = source.Set,
            purpose = "PRE_MEASUREMENT",
            requiredMeasurementType = 1,
            measurementScope = "{}",
            assignedToUserId = source.Crew,
            dueAt = DateTimeOffset.UtcNow.AddDays(1)
        });
        var task = (await Body(taskCreated, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var parent = project + $"/field-inspection-tasks/{task}";
        using var accepted = await Post(crew, parent + "/accept", new { reason = "Owned new point parent" }, taskCreated.Headers.ETag!.Tag);
        await Body(accepted, HttpStatusCode.Created);
        using var parentBeforeStart = await crew.GetAsync(parent);
        using var parentStarted = await Post(crew, parent + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, parentBeforeStart.Headers.ETag!.Tag);
        await Body(parentStarted, HttpStatusCode.Created);
        await FinishPreviousRepair(db, source, old);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking().SingleAsync(x => x.FieldInspectionTaskId == task && x.Status == FieldInspectionAssignmentStatus.Active);
        var policy = await db.Set<RepairPolicyRevision>().AsNoTracking().SingleAsync(x => x.ProjectId == source.Project);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == source.Set);
        using var parentView = await crew.GetAsync(parent);
        var scope = new RoadGuardSystem.Repositories.Repairs.RepairActualScopeData(source.Road, source.Route, source.Set, null, null, 1.2m, 1.6m, .2m, .6m);
        var grantInput = new FieldDiscoveryGrantInput(assignment.Id, policy.Id, segment.Id, scope, "Pinned point repair procedure",
            assignment.AssignedAt, DateTimeOffset.UtcNow.AddHours(2));
        using var grantCreated = await Post(pm, parent + "/point-execution-grants", grantInput, parentView.Headers.ETag!.Tag);
        var granted = await Body(grantCreated, HttpStatusCode.Created);
        var grantBody = granted.GetProperty("grant");
        var grant = grantBody.GetProperty("id").GetGuid();
        using var listed = await crew.GetAsync(parent + "/point-execution-grants");
        var permitted = await Body(listed, HttpStatusCode.OK);
        Assert.Equal(1, permitted.GetArrayLength());

        using var mobile = factory.CreateClient(new() { BaseAddress = new("https://localhost"), HandleCookies = false });
        var userName = await db.Users.Where(x => x.Id == source.Crew).Select(x => x.UserName).SingleAsync();
        await RoadGuardSystem.ApiTests.Offline.H5OfflinePositiveHttpTests.LoginAsync(mobile, userName!);
        var offline = project + "/offline";
        var device = Guid.NewGuid();
        using var deviceKeys = OfflineDeviceKeys.Generate(source.Crew, device.ToString("D"));
        using var registered = await Post(mobile, offline + "/devices", new OfflineDeviceRegisterInput(device,
            deviceKeys.PublicKeys.EncryptionPublicKey, deviceKeys.PublicKeys.SigningPublicKey));
        var registration = (await Body(registered, HttpStatusCode.Created)).GetProperty("id").GetGuid();
        var pointId = Guid.NewGuid(); var pointPath = project + $"/field-repair-points/{pointId}";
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
        var jpeg = scenario == "valid" ? await EvidenceImageFixture.GenerateImageAsync("image/jpeg", "64x48") : null;
        OfflineFieldPointCapture Capture(string purpose, byte marker)
        {
            byte[] bytes = jpeg is null ? [255, 216, 255, marker, 255, 217] : [255, 216, 255, 254, 0, 3, marker, .. jpeg.AsSpan(2)];
            var id = Guid.NewGuid(); originals.Add(id, bytes);
            var declaration = new OfflineFieldPointCapture(id, purpose, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), "image/jpeg", bytes.Length, clock.GetUtcNow());
            declarations.Add(id, declaration); return declaration;
        }
        async Task<JsonElement> Sync(string action, Guid origin, object body, OfflineFieldPointCapture[] captures, DateTimeOffset? occurred = null)
        {
            if (!combined || preparedSnapshot is null)
            {
                using var prepared = await Post(mobile, offline + "/snapshots", new OfflineSnapshotInput(registration, task, PrepareFieldPoints: true));
                preparedSnapshot = await Body(prepared, HttpStatusCode.Created);
            }
            var snapshot = preparedSnapshot.Value;
            var payload = new OfflineFieldPointPayload(pointId, action, JsonSerializer.SerializeToElement(body, Json), captures, occurred);
            var operation = new OfflineOperationInput(3, origin, origin, OfflineFieldPointProtocol.Kind(action), source.Crew, device,
                snapshot.GetProperty("id").GetGuid(), task, assignment.Id, snapshot.GetProperty("taskVersion").GetString()!,
                OfflineFieldPointProtocol.CoreHash(task, assignment.Id, source.Crew, payload), [], null, Point: payload);
            if (combined && queued.Count > 0) operation = operation with { Dependencies = [queued[^1].OriginId] };
            queued.Add(operation);
            if (combined && action != "submit") return default;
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
                Assert.Equal("point_admission_denied", item.GetProperty("code").GetString());
                Assert.False(await db.Set<FieldRepairPointEntry>().AnyAsync(x => x.PointId == pointId && x.Kind == "START"));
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
                (item.TryGetProperty("code", out var code) ? code.GetString() : item.GetProperty("state").GetString()));
            var repeated = await Send(); Assert.True(Last(repeated).GetProperty("durableAcknowledgment").GetBoolean());
            Assert.All(repeated.GetProperty("items").EnumerateArray(), x => Assert.True(x.GetProperty("durableAcknowledgment").GetBoolean()));
            return item;
        }
        await Sync("record", pointId, new { clientObservationId = pointId, assignmentId = assignment.Id }, []);
        if (!combined)
        {
            using var onlineTakeover = await Post(crew, parent + "/repair-points", new { clientObservationId = pointId, assignmentId = assignment.Id }, parentView.Headers.ETag!.Tag);
            Assert.Equal("origin_content_conflict", (await Body(onlineTakeover, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        }
        var before = Enumerable.Range(1, 3).Select(i => Capture("BEFORE", (byte)i)).ToArray();
        var measured = Enumerable.Range(11, 3).Select(i => Capture("MEASUREMENT", (byte)i)).ToArray();
        var sourceInput = new FieldDiscoverySubmitInput(Guid.NewGuid(), grant, "Signed newly discovered point", defect.DefectTypeCode,
            DefectSeverity.Low, clock.GetUtcNow(),
            new("POSITION_CHECKLIST", "SEGMENT_MARKINGS_CONFIRMED", null, null, ObservedSegmentId: segment.Id, ObservedRouteVersionId: source.Route, ObservedChainageMeters: 1.4), scope,
            [new("depth", "DepressionDepth", 1, "KNOWN", null, "LENGTH", "mm", null, null, "on road", "depth gauge", "measurement", "FIELD")],
            new() { ["DANGER"] = false }, [], policy.ChecklistVersion);
        await Sync("source", sourceInput.OriginId, sourceInput, before);
        var assessmentOrigin = Guid.NewGuid();
        await Sync("assess", assessmentOrigin, new FieldPointAssessmentInput(assessmentOrigin, sourceInput with { OriginId = assessmentOrigin }, []), before.Concat(measured).ToArray());
        var startOrigin = Guid.NewGuid(); var claimedStart = clock.GetUtcNow();
        await Sync("start", startOrigin, new FieldPointExecutionInput(startOrigin, assessmentOrigin), [], claimedStart);
        if (scenario == "late-start") return;
        if (scenario == "incident")
        {
            var incidentOrigin = Guid.NewGuid();
            await Sync("incident", incidentOrigin, new FieldPointIncidentInput(incidentOrigin, startOrigin,
                "Signed Crew stop during unfinished work; do not manufacture a finish or accepted result", []), []);
            using var incidentRead = await pm.GetAsync(pointPath);
            var incidentBody = await Body(incidentRead, HttpStatusCode.OK);
            Assert.Equal("INCIDENT_REVIEW", incidentBody.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, incidentBody.GetProperty("finishedAt").ValueKind);
            Assert.Equal("OFFLINE_UNCERTAIN", incidentBody.GetProperty("executionTimeBasis").GetString());
            using var sourceReviewed = await Post(pm, project + $"/field-observations/{pointId}/decisions",
                new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "Verify the retained source independently from unfinished signed work", null),
                Quote(incidentBody.GetProperty("sourceVersion").GetString()!));
            var reviewedSource = await Body(sourceReviewed, HttpStatusCode.Created);
            using var incidentCurrent = await pm.GetAsync(pointPath);
            var currentBody = await Body(incidentCurrent, HttpStatusCode.OK);
            using var disposition = await Post(pm, pointPath + "/dispositions", new FieldPointDispositionInput(Guid.NewGuid(), incidentOrigin,
                "NORMAL_REQUIRED", "Retain signed incident and original authority; continuation needs new native NORMAL approval",
                reviewedSource.GetProperty("version").GetString()!), incidentCurrent.Headers.ETag!.Tag);
            var disposed = (await Body(disposition, HttpStatusCode.Created)).GetProperty("point");
            Assert.Equal("NORMAL_REQUIRED", disposed.GetProperty("state").GetString());
            Assert.Equal(currentBody.GetProperty("windowExpiresAt").GetDateTimeOffset(), disposed.GetProperty("windowExpiresAt").GetDateTimeOffset());
            Assert.Equal(JsonValueKind.Null, disposed.GetProperty("finishedAt").ValueKind);
            var retained = await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId);
            Assert.Equal(startOrigin, retained.StartOriginId); Assert.Null(retained.FinishOriginId); Assert.Null(retained.ConfirmedAt);
            Assert.Equal(1, await db.Set<FieldRepairPointEntry>().CountAsync(x => x.PointId == pointId && x.Kind == "INCIDENT"));
            Assert.False(await db.Set<FieldRepairPointEntry>().AnyAsync(x => x.PointId == pointId && (x.Kind == "FINISH" || x.Kind == "CONFIRMED")));
            Assert.Equal(originalTaskCount, await db.FieldInspectionTasks.CountAsync());
            Assert.False(await db.OutboxMessages.AnyAsync(x => x.MessageType == "field.point.confirmed.v1" && x.PayloadJson.Contains(pointId.ToString())));
            return;
        }
        var finishOrigin = Guid.NewGuid(); var claimedFinish = clock.GetUtcNow();
        await Sync("finish", finishOrigin, new FieldPointExecutionInput(finishOrigin, startOrigin), [], claimedFinish);
        var after = Enumerable.Range(21, 3).Select(i => Capture("AFTER", (byte)i)).ToArray();
        var submitOrigin = Guid.NewGuid();
        await Sync("submit", submitOrigin, new FieldPointResultInput(submitOrigin, assessmentOrigin, startOrigin, finishOrigin, []), after);
        using var pointRead = await mobile.GetAsync(pointPath); var view = await Body(pointRead, HttpStatusCode.OK);
        Assert.Equal("OFFLINE_UNCERTAIN", view.GetProperty("executionTimeBasis").GetString());
        Assert.Equal(claimedStart, view.GetProperty("claimedStartedAt").GetDateTimeOffset());
        using var refreshedPm = scenario == "late-finish" ? await Login(factory, source.Pm) : null;
        var reviewer = refreshedPm ?? pm;
        var firstFile = await db.Set<OfflineEvidenceCaptureReference>().Where(x => x.ProjectId == source.Project && x.CaptureOriginId == before[0].CaptureOriginId)
            .Select(x => x.FileId).SingleAsync();
        using var pmPhoto = await reviewer.GetAsync($"/api/v1/files/{firstFile}/content");
        Assert.Equal(HttpStatusCode.OK, pmPhoto.StatusCode);
        Assert.Equal(originals[before[0].CaptureOriginId], await pmPhoto.Content.ReadAsByteArrayAsync());
        using var currentSup = await Login(factory, source.Supervisor);
        var smallPath = $"/api/v1/files/{firstFile}/content?imagePreview=640";
        if (scenario == "valid")
        {
            using var preview = await reviewer.GetAsync(smallPath);
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            Assert.Equal("image/webp", preview.Content.Headers.ContentType!.MediaType);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await currentSup.GetAsync(smallPath)).StatusCode);
        using var prematureSupPhoto = await currentSup.GetAsync($"/api/v1/files/{firstFile}/content");
        Assert.Equal(HttpStatusCode.Forbidden, prematureSupPhoto.StatusCode);
        using var anonymous = factory.CreateClient();
        using var anonymousPhoto = await anonymous.GetAsync($"/api/v1/files/{firstFile}/content");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymousPhoto.StatusCode);
        var matchesUrl = project + $"/candidates?sourceKind=FIELD_OBSERVATION&sourceId={pointId}&expand=true";
        using var matching = await reviewer.GetAsync(matchesUrl);
        Assert.True(matching.StatusCode != HttpStatusCode.InternalServerError, errors.Failure);
        var matchingBody = await Body(matching, HttpStatusCode.OK);
        Assert.Equal("FIELD_OBSERVATION", matchingBody.GetProperty("source").GetProperty("kind").GetString());
        Assert.Equal(pointId, matchingBody.GetProperty("source").GetProperty("id").GetGuid());
        Assert.Equal("field-source-review-1", matchingBody.GetProperty("algorithmVersion").GetString());
        Assert.True(matching.Headers.CacheControl?.NoStore);
        Assert.Contains(matchingBody.GetProperty("items").EnumerateArray(), x => x.GetProperty("defectId").GetGuid() == source.Defect);
        Assert.All(matchingBody.GetProperty("items").EnumerateArray(), x =>
        {
            Assert.False(x.TryGetProperty("score", out _));
            Assert.Equal(JsonValueKind.Null, x.GetProperty("distanceMeters").ValueKind);
            Assert.Contains(x.GetProperty("reasonCodes").EnumerateArray(), reason => reason.GetString() == "MANUAL_SOURCE_DECISION_REQUIRED");
        });
        using var wrongRoleMatches = await mobile.GetAsync(matchesUrl);
        await Body(wrongRoleMatches, HttpStatusCode.Forbidden);
        using var anonymousMatches = await anonymous.GetAsync(matchesUrl);
        await Body(anonymousMatches, HttpStatusCode.Unauthorized);
        using var otherProjectMatches = await reviewer.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/candidates?sourceKind=FIELD_OBSERVATION&sourceId={pointId}&expand=true");
        await Body(otherProjectMatches, HttpStatusCode.NotFound);
        using var pmView = await reviewer.GetAsync(pointPath); var pmBody = await Body(pmView, HttpStatusCode.OK);
        var decisionPath = project + $"/field-observations/{pointId}/decisions";
        var targetVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        if (scenario == "link-existing")
        {
            var link = new FieldDiscoveryDecisionInput(Guid.NewGuid(), "LINK_EXISTING", "Independently pin the actual source and target versions", source.Defect);
            using var noTargetVersion = await Post(reviewer, decisionPath, link, Quote(pmBody.GetProperty("sourceVersion").GetString()!));
            Assert.Equal("target_version_required", (await Body(noTargetVersion, HttpStatusCode.PreconditionRequired)).GetProperty("code").GetString());
            using var staleTarget = await Post(reviewer, decisionPath, link with { DefectVersion = Convert.ToBase64String(new byte[8]) }, Quote(pmBody.GetProperty("sourceVersion").GetString()!));
            Assert.Equal("concurrency_conflict", (await Body(staleTarget, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            Assert.Equal("PENDING_PM", (await db.Set<FieldDiscovery>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
        }
        using var decision = await Post(reviewer, decisionPath,
            scenario == "link-existing" ? new FieldDiscoveryDecisionInput(Guid.NewGuid(), "LINK_EXISTING", "Independently verify the exact existing defect target", source.Defect, targetVersion)
                : new FieldDiscoveryDecisionInput(Guid.NewGuid(), "KEEP_NEW", "Independently verify the signed source before result review", null),
            Quote(pmBody.GetProperty("sourceVersion").GetString()!));
        await Body(decision, HttpStatusCode.Created);
        if (scenario == "source-correction")
        {
            var decided = await decision.Content.ReadFromJsonAsync<JsonElement>();
            var decisionId = decided.GetProperty("history").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "DECISION").GetProperty("id").GetGuid();
            var sourceVersion = decided.GetProperty("version").GetString()!;
            using var beforeCorrection = await reviewer.GetAsync(pointPath);
            var input = new FieldPointSourceCorrectionInput(Guid.NewGuid(), decisionId, "UNLINK",
                "Separate source mapping without rewriting performed work or inherited authority", sourceVersion);
            using var mustStop = await Post(reviewer, pointPath + "/source-corrections", input, beforeCorrection.Headers.ETag!.Tag);
            Assert.Equal("point_source_stop_required", (await Body(mustStop, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var stopped = await Post(reviewer, pointPath + "/stop-orders", new FieldPointStopInput(Guid.NewGuid(), startOrigin,
                "Hold result while the current source mapping is explicitly corrected"), beforeCorrection.Headers.ETag!.Tag);
            var stopBody = await Body(stopped, HttpStatusCode.Created);
            var key = Guid.NewGuid().ToString();
            using var wrongRoleCorrection = await Post(mobile, pointPath + "/source-corrections", input, stopped.Headers.ETag!.Tag);
            await Body(wrongRoleCorrection, HttpStatusCode.Forbidden);
            using var corrected = await Post(reviewer, pointPath + "/source-corrections", input, stopped.Headers.ETag!.Tag, key);
            var correction = await Body(corrected, HttpStatusCode.Created);
            Assert.Equal("PENDING_PM", correction.GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, correction.GetProperty("defectId").ValueKind);
            using var correctionReplay = await Post(reviewer, pointPath + "/source-corrections", input, stopped.Headers.ETag!.Tag, key);
            Assert.Equal(correction.GetRawText(), (await Body(correctionReplay, HttpStatusCode.Created)).GetRawText());
            using var staleCorrection = await Post(reviewer, pointPath + "/source-corrections", input with { OriginId = Guid.NewGuid() }, stopped.Headers.ETag!.Tag);
            Assert.Equal("concurrency_conflict", (await Body(staleCorrection, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            using var redecided = await Post(reviewer, decisionPath, new FieldDiscoveryDecisionInput(Guid.NewGuid(), "LINK_EXISTING",
                "Relink the held source to the existing verified target with current version", source.Defect, targetVersion), corrected.Headers.ETag!.Tag);
            var linked = await Body(redecided, HttpStatusCode.Created);
            using var held = await reviewer.GetAsync(pointPath);
            var heldBody = await Body(held, HttpStatusCode.OK);
            Assert.Equal("INCIDENT_REVIEW", heldBody.GetProperty("state").GetString());
            using var disposition = await Post(reviewer, pointPath + "/dispositions", new FieldPointDispositionInput(Guid.NewGuid(),
                stopBody.GetProperty("entryId").GetGuid(), "NORMAL_REQUIRED", "Retain the performed work and continue only through a new authorized NORMAL workflow",
                linked.GetProperty("version").GetString()!), held.Headers.ETag!.Tag);
            await Body(disposition, HttpStatusCode.Created);
            var retained = await db.Set<FieldDiscoveryEntry>().AsNoTracking().SingleAsync(x => x.Id == decisionId);
            Assert.Contains("KEEP_NEW", retained.PayloadJson);
            Assert.NotNull(retained.OutcomeJson);
            var point = await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId);
            Assert.Equal("NORMAL_REQUIRED", point.State); Assert.Equal(startOrigin, point.StartOriginId); Assert.Equal(finishOrigin, point.FinishOriginId);
            Assert.Equal(originalTaskCount, await db.FieldInspectionTasks.CountAsync());
            var reviewEvents = await db.OutboxMessages.Where(x => x.MessageType == "field.observation.reviewed.v1" && x.PayloadJson.Contains(pointId.ToString())).Select(x => x.Id).ToArrayAsync();
            Assert.Equal(3, reviewEvents.Length);
            foreach (var eventId in reviewEvents)
            {
                db.ChangeTracker.Clear();
                var notice = await db.OutboxMessages.SingleAsync(x => x.Id == eventId); var fence = Guid.NewGuid();
                notice.AcquireLease("h6:" + fence.ToString("N"), DateTimeOffset.UtcNow, TimeSpan.FromMinutes(2), 32);
                await db.SaveChangesAsync();
                var claim = new H6Claim(notice.Id, notice.MessageType, notice.OccurredAtUtc, notice.PayloadJson, fence,
                    notice.LeaseExpiresAtUtc!.Value, notice.DeliveryAttemptCount);
                var dispatched = await new H6NotificationDispatchRepository(db, TimeProvider.System).DispatchAsync(claim,
                    H6NotificationCatalog.Parse(notice.Id, notice.MessageType, notice.OccurredAtUtc, notice.PayloadJson), default);
                Assert.Equal("COMMITTED", dispatched.Status);
                Assert.Equal(1, dispatched.Delivered);
            }
            var sourceNotices = await db.Notifications.AsNoTracking().Where(x => x.SourceEntityId == pointId).ToArrayAsync();
            Assert.Equal(3, sourceNotices.Length); Assert.All(sourceNotices, x => Assert.Equal(source.Crew, x.RecipientUserId));
            using var crewInbox = await crew.GetAsync("/api/v1/notifications");
            var inbox = await Body(crewInbox, HttpStatusCode.OK);
            foreach (var notice in sourceNotices) Assert.Contains(inbox.GetProperty("items").EnumerateArray(), x => x.GetProperty("id").GetGuid() == notice.Id);
            return;
        }
        using var currentPoint = await reviewer.GetAsync(pointPath);
        using var missingBasis = await Post(reviewer, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Review actual result without inventing original physical time"), currentPoint.Headers.ETag!.Tag);
        Assert.Equal("point_offline_acceptance_required", (await Body(missingBasis, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        var acceptance = new FastTrackOfflineAcceptance(FastTrackOfflineAcceptance.Policy, true, true, true, true);
        if (scenario == "late-finish")
        {
            using var noException = await Post(reviewer, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Late receipt requires an explicit timing exception", acceptance), currentPoint.Headers.ETag!.Tag);
            Assert.Equal("point_offline_timing_exception_required", (await Body(noException, HttpStatusCode.Conflict)).GetProperty("code").GetString());
            acceptance = new(FastTrackOfflineAcceptance.ReconciledPolicy, true, true, true, true, true);
        }
        using var review = await Post(reviewer, pointPath + "/reviews", new FieldPointReviewInput(Guid.NewGuid(), submitOrigin, "ACCEPT", "Review actual result without inventing original physical time", acceptance), currentPoint.Headers.ETag!.Tag);
        var reviewed = await Body(review, HttpStatusCode.Created);
        using var confirmed = await Post(reviewer, pointPath + "/final-confirmation", new FieldPointFinalInput(Guid.NewGuid(), reviewed.GetProperty("entryId").GetGuid(), "Confirm result with original time explicitly unverified"), review.Headers.ETag!.Tag);
        await Body(confirmed, HttpStatusCode.Created);
        var decidedSource = await decision.Content.ReadFromJsonAsync<JsonElement>();
        var currentDecisionId = decidedSource.GetProperty("history").EnumerateArray().Single(x => x.GetProperty("kind").GetString() == "DECISION").GetProperty("id").GetGuid();
        using var finalPoint = await reviewer.GetAsync(pointPath);
        using var immutableMapping = await Post(reviewer, pointPath + "/source-corrections", new FieldPointSourceCorrectionInput(Guid.NewGuid(),
            currentDecisionId, "UNLINK", "An accepted result must not silently change its historical target", decidedSource.GetProperty("version").GetString()!), finalPoint.Headers.ETag!.Tag);
        Assert.Equal("point_confirmed_source_immutable", (await Body(immutableMapping, HttpStatusCode.Conflict)).GetProperty("code").GetString());
        using var confirmedSupPhoto = await currentSup.GetAsync($"/api/v1/files/{firstFile}/content");
        Assert.Equal(HttpStatusCode.OK, confirmedSupPhoto.StatusCode);
        Assert.Equal(originals[before[0].CaptureOriginId], await confirmedSupPhoto.Content.ReadAsByteArrayAsync());
        if (scenario == "handover")
        {
            var importedCaptures = await db.Set<OfflineEvidenceCaptureReference>().AsNoTracking().Where(x => x.ProjectId == source.Project).ToArrayAsync();
            Assert.Equal(9, importedCaptures.Length);
            Assert.All(importedCaptures, x => { Assert.Equal(source.Pm, x.ActualUploaderId); Assert.Equal(source.Crew, x.OriginalActorId); });
            Assert.All(await db.Set<FieldRepairPointEntry>().AsNoTracking().Where(x => x.PointId == pointId && x.Kind != "REVIEWED" && x.Kind != "CONFIRMED").ToArrayAsync(),
                x => Assert.Equal(source.Crew, x.ActorId));
        }
        Assert.Equal(originalTaskCount, await db.FieldInspectionTasks.CountAsync());
        Assert.Equal("CONFIRMED", (await db.Set<FieldRepairPoint>().AsNoTracking().SingleAsync(x => x.Id == pointId)).State);
        Assert.Equal(6, await db.Set<OfflineOperationBinding>().CountAsync(x => x.ProjectId == source.Project && x.Kind.StartsWith("POINT_")));
        var downgrade = await Assert.ThrowsAsync<SqlException>(() => db.Database.GetService<IMigrator>().MigrateAsync("20261219231605_FieldPointIncidentDispositions"));
        Assert.Equal(53325, downgrade.Number);
        Assert.Contains("20261220000320_OfflineFieldPointBindings", await db.Database.GetAppliedMigrationsAsync());
        // Eligible empty later migrations can be removed before the historical guard stops downgrade.
        // Restore them so this shared SQL fixture remains at the current runtime schema.
        await db.Database.GetService<IMigrator>().MigrateAsync();
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
