using System.Net;
using System.Security.Cryptography;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.Services.Files;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class CrewCaptureAdmissionHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{

    [Fact]
    public async Task SignedCrewCaptureCommitsSourceAtomicallyAndReplaysUnderCurrentAuthority()
    {
        await using var db = fixture.CreateDbContext();
        var device = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(Guid.NewGuid(), device.ToString("D"));
        var seed = await SeedAsync(db, device, keys);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = await LoginAsync(factory, seed.CrewEmail);
        var sync = $"/api/v1/projects/{seed.Project}/offline/sync";
        var admission = $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}/capture-admissions";
        var input = seed.Capture;
        var declaration = new CrewTaskCaptureDeclaration(input.RevisionId, input.TimeAnchorId, 1, input.ClientResultId,
            input.CaptureOriginId, input.Purpose, input.CapturedAt, 10.77, 106.701, 6, "image/jpeg", 1024, input.ChecksumSha256);
        var operation = new OfflineOperationInput(3, input.OriginId, input.OriginId, "CREW_TASK_CAPTURE",
            seed.Crew, input.DeviceId, input.SnapshotId, seed.Task, input.AssignmentId, "AQAAAAAAAAA=",
            OfflineWorkflowEngine.CrewCaptureCoreHash(declaration), [], null, CrewCapture: declaration);
        OfflineSignedBatchInput Signed(Guid id, params OfflineOperationInput[] operations)
        {
            var manifest = OfflineWorkflowEngine.CanonicalManifest(seed.Project, id, seed.Registration,
                operations.Select(OfflineWorkflowEngine.Describe).ToArray());
            return new(id, seed.Registration, operations, OfflinePackageAuthentication.SignClaim(manifest, keys));
        }

        var batch = Signed(Guid.NewGuid(), operation);
        using var unauthorized = await PostAsync(client, sync, batch with { Signature = Convert.ToBase64String(new byte[64]) }, Guid.NewGuid());
        await AssertProblemAsync(unauthorized, HttpStatusCode.BadRequest, "offline_signature_invalid");
        var wrongOrigin = Guid.NewGuid();
        var wrongDeclaration = declaration with { CaptureOriginId = Guid.NewGuid(), Round = 2 };
        var wrongRound = operation with
        {
            OriginId = wrongOrigin,
            EffectId = wrongOrigin,
            CrewCapture = wrongDeclaration,
            CorePayloadHash = OfflineWorkflowEngine.CrewCaptureCoreHash(wrongDeclaration)
        };
        using var partial = await PostAsync(client, sync, Signed(Guid.NewGuid(), operation, wrongRound), Guid.NewGuid());
        await AssertProblemAsync(partial, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        Assert.Equal(0, await CountSourcesAsync(db, seed.Project));

        using var accepted = await PostAsync(client, sync, batch, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
        var response = await accepted.Content.ReadFromJsonAsync<JsonElement>();
        var item = Assert.Single(response.GetProperty("items").EnumerateArray());
        Assert.True(item.GetProperty("durableAcknowledgment").GetBoolean());
        var saved = await client.GetFromJsonAsync<JsonElement>(sync.Replace("/sync", "/batches/", StringComparison.Ordinal) +
            response.GetProperty("batchId").GetGuid());
        Assert.Equal(item.GetProperty("canonicalOriginId").GetGuid(),
            Assert.Single(saved.GetProperty("items").EnumerateArray()).GetProperty("canonicalOriginId").GetGuid());

        using var repeat = await PostAsync(client, sync, batch, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.OK, repeat.StatusCode);
        var replayed = await repeat.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(response.GetProperty("batchId").GetGuid(), replayed.GetProperty("batchId").GetGuid());
        Assert.Equal(1, await CountSourcesAsync(db, seed.Project));

        var changed = declaration with { ChecksumSha256 = new string('b', 64) };
        var conflicting = Signed(Guid.NewGuid(), operation with
        {
            CrewCapture = changed,
            CorePayloadHash = OfflineWorkflowEngine.CrewCaptureCoreHash(changed)
        });
        using var conflict = await PostAsync(client, sync, conflicting, Guid.NewGuid());
        await AssertProblemAsync(conflict, HttpStatusCode.Conflict, "origin_content_conflict");

        using var admitted = await PostAsync(client, admission, input, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, admitted.StatusCode);

        db.Add(OfflineDeviceRevocation.Record(Guid.NewGuid(), seed.Project, seed.Registration, seed.Crew,
            DateTimeOffset.UtcNow, "Device lost"));
        await db.SaveChangesAsync();
        using var revoked = await PostAsync(client, sync, batch, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }

    [Fact]
    public async Task SignedCurrentConditionRequiresFreshCaptureForOpenAttemptBeforeAdmission()
    {
        await using var db = fixture.CreateDbContext();
        var device = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(Guid.NewGuid(), device.ToString("D"));
        var seed = await SeedAsync(db, device, keys);
        await ExecuteSchemaAsync(db, "RC4-PM11.schema.sql");
        await ExecuteSchemaAsync(db, "RC4-PM11.schema.sql");
        var requestedAt = DateTimeOffset.UtcNow.AddMinutes(-5);
        var attemptId = Guid.NewGuid();
        var incidentId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskIncidents (Id, ProjectId, TaskId, AssignmentId, Round,
                ClientResultId, LocalDefectId, DefectCode, State, Reason, RejectionCode, BeforeLockProven,
                BeforeOriginIds, SourceIds, VerificationAttemptId, RequestedAt, [Version])
            VALUES ({incidentId}, {seed.Project}, {seed.Task}, {seed.Capture.AssignmentId}, 1,
                {seed.Capture.ClientResultId}, {Guid.NewGuid()}, 'POTHOLE', 'VERIFY_REQUIRED',
                'EVIDENCE_LOST', 'photo_set_incomplete', 1, '[]', '[]', {attemptId}, {requestedAt}, 2)
            """);

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var root = $"/api/v1/projects/{seed.Project}";
        var syncPath = root + "/offline/sync";
        var admissionPath = root + $"/crew-tasks/{seed.Task}/capture-admissions";

        CrewTaskCaptureAdmissionInput Input(Guid id, DateTimeOffset at) =>
            seed.Capture with
            {
                ClientResultId = id,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                Purpose = "CURRENT_CONDITION",
                CapturedAt = at
            };

        Task<HttpResponseMessage> SubmitSourceAsync(CrewTaskCaptureAdmissionInput input)
        {
            var capture = new CrewTaskCaptureDeclaration(input.RevisionId, input.TimeAnchorId, 1, input.ClientResultId,
                input.CaptureOriginId, input.Purpose, input.CapturedAt, 10.77, 106.701, 60, "image/png", 1024, input.ChecksumSha256);
            var operation = new OfflineOperationInput(3, input.OriginId, input.OriginId, "CREW_TASK_CAPTURE", seed.Crew,
                input.DeviceId, input.SnapshotId, seed.Task, input.AssignmentId, "AQAAAAAAAAA=",
                OfflineWorkflowEngine.CrewCaptureCoreHash(capture), [], null, CrewCapture: capture);
            var batchId = Guid.NewGuid();
            var manifest = OfflineWorkflowEngine.CanonicalManifest(seed.Project, batchId, seed.Registration,
                [OfflineWorkflowEngine.Describe(operation)]);
            return PostAsync(crew, syncPath, new OfflineSignedBatchInput(batchId, seed.Registration,
                [operation], OfflinePackageAuthentication.SignClaim(manifest, keys)), Guid.NewGuid());
        }

        using var unbound = await SubmitSourceAsync(Input(seed.Capture.ClientResultId, requestedAt));
        await AssertProblemAsync(unbound, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        using var stale = await SubmitSourceAsync(Input(attemptId, requestedAt.AddTicks(-1)));
        await AssertProblemAsync(stale, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        Assert.Equal(0, await CountSourcesAsync(db, seed.Project));

        var current = Input(attemptId, requestedAt);
        using var accepted = await SubmitSourceAsync(current);
        await ReadBodyAsync(accepted, HttpStatusCode.OK);
        var admissionKey = Guid.NewGuid();
        using var admitted = await PostAsync(crew, admissionPath, current, admissionKey);
        var receipt = await ReadBodyAsync(admitted, HttpStatusCode.Created);

        var upload = new
        {
            purpose = "CURRENT_CONDITION",
            projectId = seed.Project,
            targetId = seed.Task,
            fileName = "current.png",
            mediaType = "image/png",
            sizeBytes = 1024,
            checksumSha256 = current.ChecksumSha256
        };
        var offlineUpload = new { admissionId = receipt.GetProperty("admissionId").GetGuid(), current.CaptureOriginId, upload };
        using var direct = await PostAsync(crew, "/api/v1/uploads", upload, Guid.NewGuid());
        await AssertProblemAsync(direct, HttpStatusCode.Forbidden, "access_forbidden");
        using var created = await PostAsync(crew, "/api/v1/offline/uploads", offlineUpload, Guid.NewGuid());
        var session = await ReadBodyAsync(created, HttpStatusCode.Created);
        var uploadPath = $"/api/v1/uploads/{session.GetProperty("id").GetGuid()}";
        var filePath = $"/api/v1/files/{session.GetProperty("fileId").GetGuid()}";
        using var manager = await LoginAsync(factory, seed.ManagerEmail);
        using var managerSession = await manager.GetAsync(uploadPath);
        using var managerFile = await manager.GetAsync(filePath);
        await AssertProblemAsync(managerSession, HttpStatusCode.Forbidden, "access_forbidden");
        await AssertProblemAsync(managerFile, HttpStatusCode.Forbidden, "access_forbidden");
        using var ownSession = await crew.GetAsync(uploadPath);
        await ReadBodyAsync(ownSession, HttpStatusCode.OK);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskIncidents SET State='REVIEW_REQUIRED' WHERE Id={incidentId}
            """);
        using var closedSession = await crew.GetAsync(uploadPath);
        await AssertProblemAsync(closedSession, HttpStatusCode.Forbidden, "access_forbidden");
        using var afterClose = await SubmitSourceAsync(Input(attemptId, requestedAt));
        await AssertProblemAsync(afterClose, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        using var lateAdmission = await PostAsync(crew, admissionPath, current, Guid.NewGuid());
        await AssertProblemAsync(lateAdmission, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        using var replay = await PostAsync(crew, admissionPath, current, admissionKey);
        Assert.Equal(receipt.GetProperty("admissionId").GetGuid(),
            (await ReadBodyAsync(replay, HttpStatusCode.Created)).GetProperty("admissionId").GetGuid());
        Assert.Equal(1, await CountSourcesAsync(db, seed.Project));
    }

    private static Task<int> CountSourcesAsync(RoadGuardDbContext db, Guid project) =>
        db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskCaptureSources WHERE ProjectId={project}").SingleAsync();


    [Fact]
    public async Task CrewUploadsSignedSurveyPhotosToMinioAndManagerReadsOnlySubmittedEvidence()
    {
        await using var minio = await OwnedWebMinio.StartAsync(createBucket: true);
        await using var db = fixture.CreateDbContext();
        var device = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(Guid.NewGuid(), device.ToString("D"));
        var seed = await SeedAsync(db, device, keys, offered: true);
        using var logs = new InMemoryLogProvider();
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString, loggerProvider: logs,
            configureTestServices: services =>
            {
                minio.Configure(services);
                services.PostConfigure<RoadGuardSystem.Repositories.Options.UploadSessionOptions>(
                    options => options.OfflineMultipartRestartEnabled = true);
            }, allowExternalStorage: true);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        using var pm = await LoginAsync(factory, seed.ManagerEmail);
        using var storage = new HttpClient();

        var project = $"/api/v1/projects/{seed.Project}";
        var task = project + $"/crew-tasks/{seed.Task}";
        using var offeredTask = await crew.GetAsync(task);
        await ReadBodyAsync(offeredTask, HttpStatusCode.OK);
        var bundleUrl = task + $"/bundle?assignmentId={seed.Capture.AssignmentId}";
        using var beforeAccept = await crew.GetAsync(bundleUrl);
        Assert.Equal(HttpStatusCode.Conflict, beforeAccept.StatusCode);
        using var acceptedTask = await PostAsync(crew, task + "/accept",
            (await CrewPreparationTestClient.Download(crew, task, seed.Capture.AssignmentId, device)).Request, Guid.NewGuid(), offeredTask.Headers.ETag!.Tag);
        await ReadBodyAsync(acceptedTask, HttpStatusCode.OK);
        var bundle = await crew.GetFromJsonAsync<JsonElement>(bundleUrl);
        var captured = seed.Capture with
        {
            DeviceId = bundle.GetProperty("deviceId").GetGuid(),
            SnapshotId = bundle.GetProperty("snapshotId").GetGuid(),
            RevisionId = bundle.GetProperty("policy").GetProperty("revisionId").GetGuid(),
            TimeAnchorId = bundle.GetProperty("timeAnchorId").GetGuid(),
            CapturedAt = DateTimeOffset.UtcNow
        };
        var version = acceptedTask.Headers.ETag!.Tag;
        var position = new { latitude = 10.77, longitude = 106.701, accuracyMeters = 6 };
        Task<HttpResponseMessage> SignCaptureAsync(CrewTaskCaptureAdmissionInput capture, int size)
        {
            var declaration = new CrewTaskCaptureDeclaration(capture.RevisionId, capture.TimeAnchorId, 1, capture.ClientResultId,
                capture.CaptureOriginId, capture.Purpose, capture.CapturedAt, position.latitude, position.longitude,
                position.accuracyMeters, "image/png", size, capture.ChecksumSha256);
            var operation = new OfflineOperationInput(3, capture.OriginId, capture.OriginId, "CREW_TASK_CAPTURE", seed.Crew,
                capture.DeviceId, capture.SnapshotId, seed.Task, capture.AssignmentId, version.Trim('"'),
                OfflineWorkflowEngine.CrewCaptureCoreHash(declaration), [], null, CrewCapture: declaration);
            var batchId = Guid.NewGuid();
            var manifest = OfflineWorkflowEngine.CanonicalManifest(seed.Project, batchId, seed.Registration,
                [OfflineWorkflowEngine.Describe(operation)]);
            return PostAsync(crew, project + "/offline/sync",
                new OfflineSignedBatchInput(batchId, seed.Registration, [operation], OfflinePackageAuthentication.SignClaim(manifest, keys)),
                Guid.NewGuid());
        }

        var photos = new List<object>();
        var verified = new List<(Guid FileId, byte[] Bytes)>();
        var png = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+j1ioAAAAASUVORK5CYII=");
        for (byte index = 1; index <= 3; index++)
        {
            byte[] bytes = [.. png, index];
            var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
            var capture = captured with { OriginId = Guid.NewGuid(), CaptureOriginId = Guid.NewGuid(), ChecksumSha256 = hash };
            using var sync = await SignCaptureAsync(capture, bytes.Length);
            await ReadBodyAsync(sync, HttpStatusCode.OK);
            using var admitted = await PostAsync(crew, task + "/capture-admissions", capture, Guid.NewGuid());
            var receipt = await ReadBodyAsync(admitted, HttpStatusCode.Created);
            var upload = new
            {
                purpose = "BEFORE",
                projectId = seed.Project,
                targetId = seed.Task,
                fileName = "site.png",
                mediaType = "image/png",
                sizeBytes = bytes.Length,
                checksumSha256 = hash
            };
            var uploadRequest = new { admissionId = receipt.GetProperty("admissionId").GetGuid(), capture.CaptureOriginId, upload };
            const string create = "/api/v1/offline/uploads";
            using var badUpload = await PostAsync(crew, create,
                uploadRequest with { upload = upload with { sizeBytes = bytes.Length + 1 } }, Guid.NewGuid());
            Assert.Equal(HttpStatusCode.NotFound, badUpload.StatusCode);
            var key = Guid.NewGuid();
            using var created = await PostAsync(crew, create, uploadRequest, key);
            var session = await ReadBodyAsync(created, HttpStatusCode.Created);
            var uploadId = session.GetProperty("id").GetGuid();
            var fileId = session.GetProperty("fileId").GetGuid();
            using var replay = await PostAsync(crew, create, uploadRequest, key);
            Assert.Equal(uploadId, (await ReadBodyAsync(replay, HttpStatusCode.Created)).GetProperty("id").GetGuid());

            if (index == 1)
            {
                // Inject the durable failure marker normally written by multipart recovery.
                await db.Database.ExecuteSqlInterpolatedAsync($"""
                    UPDATE UploadSessions SET Status=5, FailureCode='multipart_restart_required',
                        MultipartPhase='TERMINAL', MultipartFence={Guid.NewGuid()} WHERE Id={uploadId}
                    """);
                var restart = new { uploadRequest.admissionId, uploadRequest.CaptureOriginId, upload, restartUploadId = uploadId };
                var restartKey = Guid.NewGuid();
                using var restarted = await PostAsync(crew, create, restart, restartKey);
                var replacement = await ReadBodyAsync(restarted, HttpStatusCode.Created);
                Assert.Equal(fileId, replacement.GetProperty("fileId").GetGuid());
                Assert.NotEqual(uploadId, replacement.GetProperty("id").GetGuid());
                uploadId = replacement.GetProperty("id").GetGuid();
                using var restartReplay = await PostAsync(crew, create, restart, restartKey);
                Assert.Equal(uploadId, (await ReadBodyAsync(restartReplay, HttpStatusCode.Created)).GetProperty("id").GetGuid());
            }

            var uploadPath = $"/api/v1/uploads/{uploadId}";
            using var urls = await PostAsync(crew, uploadPath + "/part-urls", new { partNumbers = new[] { 1 } }, Guid.NewGuid());
            var parts = await ReadBodyAsync(urls, HttpStatusCode.OK);
            using var content = new ByteArrayContent(bytes);
            using var put = await storage.PutAsync(parts.GetProperty("parts")[0].GetProperty("url").GetString(), content);
            Assert.Equal(HttpStatusCode.OK, put.StatusCode);
            var metadata = await crew.GetFromJsonAsync<JsonElement>(uploadPath);
            using var complete = new HttpRequestMessage(HttpMethod.Post, uploadPath + "/complete")
            {
                Content = JsonContent.Create(new
                {
                    parts = new[] { new { partNumber = 1, eTag = put.Headers.ETag!.Tag } },
                    checksumSha256 = hash
                })
            };
            complete.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            complete.Headers.TryAddWithoutValidation("If-Match", metadata.GetProperty("version").GetString());
            using var completed = await crew.SendAsync(complete);
            await ReadBodyAsync(completed, HttpStatusCode.Accepted);
            await using (var services = factory.Services.CreateAsyncScope())
                await services.ServiceProvider.GetRequiredService<IUploadService>().ProcessOneVerificationAsync();
            var stored = await crew.GetFromJsonAsync<JsonElement>($"/api/v1/files/{fileId}");
            Assert.Equal("VERIFIED", stored.GetProperty("status").GetString());
            using var premature = await pm.GetAsync(task + $"/evidence/{fileId}");
            Assert.Equal(HttpStatusCode.NotFound, premature.StatusCode);
            photos.Add(new { fileId, capture.CaptureOriginId });
            verified.Add((fileId, bytes));
        }

        var c = captured;
        var report = new
        {
            c.AssignmentId,
            c.DeviceId,
            c.SnapshotId,
            c.RevisionId,
            c.TimeAnchorId,
            batchId = Guid.NewGuid(),
            entries = new[] { new { c.ClientResultId, kind = "OBSERVATION", localDefectId = Guid.NewGuid(), code = "POTHOLE",
                point = new { position.latitude, position.longitude, position.accuracyMeters, c.CapturedAt },
                before = photos, outcome = "OBSERVED" } }
        };
        using var submitted = await PostAsync(crew, task + "/result-batches", report, Guid.NewGuid());
        var result = await ReadBodyAsync(submitted, HttpStatusCode.OK);
        var accepted = Assert.Single(result.GetProperty("receipts").EnumerateArray());
        Assert.Equal("ACCEPTED", accepted.GetProperty("status").GetString());
        var results = await pm.GetFromJsonAsync<JsonElement>(project + $"/results?taskId={seed.Task}");
        var resultId = accepted.GetProperty("resultId").GetGuid();
        Assert.Equal(resultId, Assert.Single(results.GetProperty("items").EnumerateArray()).GetProperty("resultId").GetGuid());
        var refs = results.GetProperty("items")[0].GetProperty("evidenceRefs").EnumerateArray().ToArray();
        var cards = await pm.GetFromJsonAsync<JsonElement>(project + $"/operations/results?taskId={seed.Task}");
        var photo = Assert.Single(cards.GetProperty("items").EnumerateArray()).GetProperty("before")[0];
        Assert.Equal(verified[0].FileId, photo.GetProperty("fileId").GetGuid());
        var sourceId = photo.GetProperty("sourceId").GetGuid();
        Assert.Equal(refs[0].GetProperty("sourceId").GetGuid(), sourceId);
        using var preview = await pm.GetAsync(project + $"/evidence/{verified[0].FileId}?sourceId={sourceId}");
        var ticket = await ReadBodyAsync(preview, HttpStatusCode.OK);
        Assert.Equal(verified[0].Bytes, await pm.GetByteArrayAsync(ticket.GetProperty("contentUrl").GetString()));
        var thumbnailUrl = ticket.GetProperty("contentUrl").GetString() + "&thumbnail=true";
        using var thumbnail = await pm.GetAsync(thumbnailUrl);
        Assert.Equal(HttpStatusCode.OK, thumbnail.StatusCode);
        Assert.Equal("image/webp", thumbnail.Content.Headers.ContentType?.MediaType);
        Assert.True(thumbnail.Headers.CacheControl?.NoStore);
        var reduced = await thumbnail.Content.ReadAsByteArrayAsync();
        Assert.Equal("WEBP"u8.ToArray(), reduced[8..12]);
        Assert.Equal(reduced, await pm.GetByteArrayAsync(thumbnailUrl));
        Assert.Equal(HttpStatusCode.NotFound, (await crew.GetAsync(thumbnailUrl)).StatusCode);
        using var unrelated = await pm.GetAsync(project + $"/evidence/{verified[1].FileId}?sourceId={sourceId}");
        await AssertProblemAsync(unrelated, HttpStatusCode.Forbidden, "evidence_forbidden");
        var extraPhoto = c with { OriginId = Guid.NewGuid(), CaptureOriginId = Guid.NewGuid() };
        using var extra = await SignCaptureAsync(extraPhoto, png.Length);
        await AssertProblemAsync(extra, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskRouteHolds WHERE TaskId={seed.Task}
            """).SingleAsync());
        using var completedTask = await PostAsync(crew, task + "/complete",
            new CrewTaskCompleteInput(c.AssignmentId, [resultId], false, null, DateTimeOffset.UtcNow), Guid.NewGuid(), version);
        var completedSurvey = await ReadBodyAsync(completedTask, HttpStatusCode.OK);
        Assert.Equal("COMPLETED", completedSurvey.GetProperty("state").GetString());
        Assert.True(completedSurvey.GetProperty("routeReleased").GetBoolean());
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskRouteHolds WHERE TaskId={seed.Task}
            """).SingleAsync());
        foreach (var (fileId, bytes) in verified)
        {
            var evidence = await pm.GetFromJsonAsync<JsonElement>(task + $"/evidence/{fileId}");
            var url = evidence.GetProperty("contentUrl").GetString();
            using var sharedProof = await crew.GetAsync(url);
            Assert.Equal(HttpStatusCode.NotFound, sharedProof.StatusCode);
            using var response = await pm.GetAsync(url);
            Assert.True(response.StatusCode == HttpStatusCode.OK,
                $"Evidence download returned {response.StatusCode}. {string.Join('\n', logs.CombinedEntries.Split('\n')
                    .Where(line => line.Contains("Exception", StringComparison.Ordinal) || line.Contains(" at RoadGuardSystem.API.Controllers.Crew", StringComparison.Ordinal)))}");
            Assert.Equal(bytes, await response.Content.ReadAsByteArrayAsync());
        }
    }

    private static async Task<JsonElement> ReadBodyAsync(HttpResponseMessage response, HttpStatusCode status)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(status == response.StatusCode, $"Expected {status}, got {response.StatusCode}: {raw}");
        return JsonSerializer.Deserialize<JsonElement>(raw);
    }

    [Fact]
    public async Task CaptureAdmissionRequiresExactVerifiedSourceAndRechecksCurrentAuthorityOnReplay()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = await LoginAsync(factory, seed.CrewEmail);

        var route = $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}/capture-admissions";
        var key = Guid.NewGuid();
        var input = seed.Capture;
        // M31 receives typed declarations but must never create a source from the request.
        using var unknown = await PostAsync(client, route, input, key);
        await AssertProblemAsync(unknown, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        Assert.Equal(0, await CountAdmissionsAsync(db, seed.Project));

        // Seed the durable source directly to isolate M31 from signed sync.
        await SeedVerifiedSourceAsync(db, seed, input);
        using var wrongResult = await PostAsync(client, route, input with { ClientResultId = Guid.NewGuid() }, key);
        await AssertProblemAsync(wrongResult, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        using var wrongTime = await PostAsync(client, route, input with { CapturedAt = input.CapturedAt.AddSeconds(1) }, key);
        await AssertProblemAsync(wrongTime, HttpStatusCode.UnprocessableEntity, "invalid_origin");

        using var admitted = await PostAsync(client, route, input, key);
        Assert.Equal(HttpStatusCode.Created, admitted.StatusCode);
        var receipt = await admitted.Content.ReadFromJsonAsync<CrewTaskCaptureAdmissionResponse>();
        Assert.NotNull(receipt);
        Assert.Equal(input.CaptureOriginId, receipt.CaptureOriginId);
        Assert.Equal(seed.Task, receipt.UploadTargetId);

        using var changed = await PostAsync(client, route, input with { ChecksumSha256 = new string('b', 64) }, key);
        await AssertProblemAsync(changed, HttpStatusCode.Conflict, "idempotency_conflict");
        using var anotherKey = await PostAsync(client, route, input, Guid.NewGuid());
        Assert.Equal(HttpStatusCode.Created, anotherKey.StatusCode);
        Assert.Equal(receipt, await anotherKey.Content.ReadFromJsonAsync<CrewTaskCaptureAdmissionResponse>());
        Assert.Equal(1, await CountAdmissionsAsync(db, seed.Project));

        var otherCapture = input with { OriginId = Guid.NewGuid(), CaptureOriginId = Guid.NewGuid() };
        await SeedVerifiedSourceAsync(db, seed, otherCapture);
        var resultJson = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskResults (Id, ProjectId, TaskId, AssignmentId, Round, ClientResultId, PayloadHash,
                Kind, ResultJson, State, ReceivedAt)
            VALUES ({Guid.NewGuid()}, {seed.Project}, {seed.Task}, {input.AssignmentId}, 1, {input.ClientResultId},
                {new string('c', 64)}, 'OBSERVATION', {resultJson}, 'PENDING_PM', {DateTimeOffset.UtcNow})
            """);

        using var lateAddition = await PostAsync(client, route, otherCapture, Guid.NewGuid());
        await AssertProblemAsync(lateAddition, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        using var replay = await PostAsync(client, route, input, key);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(receipt, await replay.Content.ReadFromJsonAsync<CrewTaskCaptureAdmissionResponse>());

        db.Add(OfflineDeviceRevocation.Record(Guid.NewGuid(), seed.Project, seed.Registration, seed.Crew,
            DateTimeOffset.UtcNow, "Device lost"));
        await db.SaveChangesAsync();
        using var revoked = await PostAsync(client, route, input, key);
        await AssertProblemAsync(revoked, HttpStatusCode.UnprocessableEntity, "invalid_origin");
        Assert.Equal(1, await CountAdmissionsAsync(db, seed.Project));
    }

    [Fact]
    public async Task ResultBatchCommitsVerifiedRowAndRetainsPendingRowForProgressAndReplay()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var client = await LoginAsync(factory, seed.CrewEmail);
        var task = $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}";
        var capture = seed.Capture;
        var rulePoint = new { latitude = 10.77, longitude = 106.701, accuracyMeters = 6, capture.CapturedAt };
        var pendingId = Guid.NewGuid();
        var oversizedId = Guid.NewGuid();
        var oversizedBefore = Enumerable.Range(0, 6)
            .Select(_ => (object)new { fileId = Guid.NewGuid(), captureOriginId = Guid.NewGuid() }).ToArray();
        var before = new object[5];
        var pendingBefore = new object[5];
        for (var index = 0; index < before.Length; index++)
        {
            before[index] = await SeedUploadProofAsync(db, seed, capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ChecksumSha256 = new string((char)('1' + index), 64)
            }, UploadSessionStatus.Verified);
            pendingBefore[index] = await SeedUploadProofAsync(db, seed, capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ClientResultId = pendingId,
                ChecksumSha256 = new string((char)('a' + index), 64)
            }, UploadSessionStatus.Verifying);
        }

        var batch = new
        {
            capture.AssignmentId,
            capture.DeviceId,
            capture.SnapshotId,
            capture.RevisionId,
            capture.TimeAnchorId,
            batchId = Guid.NewGuid(),
            entries = new[]
            {
                new { capture.ClientResultId, kind = "OBSERVATION", localDefectId = Guid.NewGuid(),
                    code = "POTHOLE", point = rulePoint, before, outcome = "OBSERVED" },
                new { ClientResultId = oversizedId, kind = "OBSERVATION", localDefectId = Guid.NewGuid(),
                    code = "POTHOLE", point = rulePoint, before = oversizedBefore, outcome = "OBSERVED" },
                new { ClientResultId = pendingId, kind = "OBSERVATION", localDefectId = Guid.NewGuid(),
                    code = "POTHOLE", point = rulePoint, before = pendingBefore, outcome = "OBSERVED" }
            }
        };
        var key = Guid.NewGuid();
        using var result = await PostAsync(client, task + "/result-batches", batch, key);
        Assert.Equal(HttpStatusCode.OK, result.StatusCode);
        var response = await result.Content.ReadFromJsonAsync<JsonElement>();
        var receipts = response.GetProperty("receipts");
        var accepted = Assert.Single(receipts.EnumerateArray(), row =>
            row.GetProperty("clientResultId").GetGuid() == capture.ClientResultId);
        var oversized = Assert.Single(receipts.EnumerateArray(), row => row.GetProperty("clientResultId").GetGuid() == oversizedId);
        Assert.Equal("REJECTED", oversized.GetProperty("status").GetString());
        Assert.Equal("photo_set_incomplete", oversized.GetProperty("code").GetString());
        var pending = Assert.Single(receipts.EnumerateArray(), row => row.GetProperty("clientResultId").GetGuid() == pendingId);
        Assert.Equal("ACCEPTED", accepted.GetProperty("status").GetString());
        var resultId = accepted.GetProperty("resultId").GetGuid();
        var timing = accepted.GetProperty("timing");
        Assert.True(timing.GetProperty("syncLate").GetBoolean());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("workLate").ValueKind);
        Assert.Equal("RETRY", pending.GetProperty("status").GetString());
        Assert.Equal("file_not_ready", pending.GetProperty("code").GetString());
        Assert.False(response.GetProperty("routeReleased").GetBoolean());

        using var replay = await PostAsync(client, task + "/result-batches", batch, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        var repeated = await replay.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(receipts.GetRawText(), repeated.GetProperty("receipts").GetRawText());
        var progress = await client.GetFromJsonAsync<JsonElement>(
            task + $"/progress?assignmentId={capture.AssignmentId:D}&round=1&batchId={batch.batchId:D}");
        Assert.Equal(resultId, Assert.Single(progress.GetProperty("receivedIds").EnumerateArray()).GetGuid());
        var recovered = Assert.Single(progress.GetProperty("batches").EnumerateArray());
        Assert.Equal(batch.batchId, recovered.GetProperty("batchId").GetGuid());
        Assert.Equal(receipts.GetRawText(), recovered.GetProperty("receipts").GetRawText());
        Assert.Equal(timing.GetProperty("receivedAt").GetDateTimeOffset(),
            Assert.Single(progress.GetProperty("history").EnumerateArray()).GetProperty("timing").GetProperty("receivedAt").GetDateTimeOffset());
        Assert.Equal(1, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskResults WHERE ProjectId={seed.Project} AND TaskId={seed.Task}
            """).SingleAsync());
    }

    [Theory]
    [InlineData(-1, 0, 0, true)]
    [InlineData(0, 0, 0, false)]
    [InlineData(-10, 1, 0, false)]
    [InlineData(-10, 0, -1, false)]
    public async Task FastTrackUsesLastVerifiedPhotoInEachPhase(int startOffset, int performedOffset,
        int finishOffset, bool shouldAccept)
    {
        await using var db = fixture.CreateDbContext();
        var seed = await SeedAsync(db);
        var capture = seed.Capture;
        await FixedDefectCatalogFixture.SeedAsync(db);
        var cutoff = capture.CapturedAt.AddMinutes(15);
        var start = cutoff.AddMinutes(startOffset);
        var finish = start.AddMinutes(2);
        const string emptyObject = "{}";
        var nextDraft = Guid.NewGuid();
        var nextRevision = Guid.NewGuid();
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        var policyRule = JsonSerializer.Serialize(new ProjectFastTrackPolicyRule("POTHOLE", "CONDITIONAL",
            CheckIds: ["SAFE"], MethodRef: "PATCH", MaxLengthMm: 500, MaxWidthMm: 500, MaxDepthMm: 50, MaxVolumeM3: "0.012500000"), json);
        var methods = JsonSerializer.Serialize(new[] { new ProjectFastTrackPolicyMethod("PATCH", "Patch small pothole") }, json);
        var sections = JsonSerializer.Serialize(new[] { new { fromM = 0, toM = 220, warrantyEndsAt = cutoff.AddDays(1) } });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET EndsAt={cutoff}, RouteSnapshot=JSON_MODIFY(RouteSnapshot, '$.sections',
                JSON_QUERY({sections})) WHERE Id={seed.Task};
            UPDATE dbo.ProjectFastTrackPolicyRevisions SET Methods={methods}, ValidUntil={cutoff} WHERE Id={capture.RevisionId};
            INSERT dbo.ProjectFastTrackPolicyRules (RevisionId,Code,Definition) VALUES ({capture.RevisionId},'POTHOLE',{policyRule});
            INSERT dbo.ProjectFastTrackPolicyDrafts (Id,ProjectId,CreatedAt,CreatedBy,Definition)
            SELECT {nextDraft},ProjectId,{cutoff},PublishedBy,{emptyObject}
            FROM dbo.ProjectFastTrackPolicyRevisions WHERE Id={capture.RevisionId};
            INSERT dbo.ProjectFastTrackPolicyRevisions (Id,ProjectId,DraftId,RevisionNo,EffectiveAt,PublishedBy,Methods)
            SELECT {nextRevision},ProjectId,{nextDraft},2,{cutoff},PublishedBy,'[]'
            FROM dbo.ProjectFastTrackPolicyRevisions WHERE Id={capture.RevisionId};
            INSERT dbo.ProjectFastTrackPolicyHeads (ProjectId,RevisionId) VALUES ({seed.Project},{nextRevision});
            """);
        var before = new CrewResultPhotoInput[3];
        var after = new CrewResultPhotoInput[3];
        for (var index = 0; index < before.Length; index++)
        {
            before[index] = await SeedUploadProofAsync(db, seed, capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                CapturedAt = start.AddSeconds(-index),
                ChecksumSha256 = new string((char)('1' + index), 64)
            }, UploadSessionStatus.Verified);
            after[index] = await SeedUploadProofAsync(db, seed, capture with
            {
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                CapturedAt = finish.AddSeconds(-index),
                ChecksumSha256 = new string((char)('4' + index), 64),
                Purpose = "AFTER"
            }, UploadSessionStatus.Verified, hasGps: false);
        }

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        var root = $"/api/v1/projects/{seed.Project}";
        var task = root + $"/crew-tasks/{seed.Task}";
        var batch = new
        {
            capture.AssignmentId,
            capture.DeviceId,
            capture.SnapshotId,
            capture.RevisionId,
            capture.TimeAnchorId,
            batchId = Guid.NewGuid(),
            entries = new[]
            {
                new { capture.ClientResultId, kind = "FAST_TRACK", localDefectId = Guid.NewGuid(), code = "POTHOLE",
                    point = before[0].Capture, before, after, performedAt = start.AddMinutes(performedOffset),
                    finishedAt = finish.AddMinutes(finishOffset),
                    measurements = new { lengthMm = 200, widthMm = 100, depthMm = 10, checklist = new Dictionary<string, bool> { ["SAFE"] = true } } }
            }
        };
        var url = task + "/result-batches";
        using var submitted = await PostAsync(crew, url, batch, Guid.NewGuid());
        var body = await ReadBodyAsync(submitted, HttpStatusCode.OK);
        var receipt = Assert.Single(body.GetProperty("receipts").EnumerateArray());
        Assert.Equal(shouldAccept ? "ACCEPTED" : "REJECTED", receipt.GetProperty("status").GetString());
        if (!shouldAccept)
        {
            Assert.Equal("validation_error", receipt.GetProperty("code").GetString());
            return;
        }

        var resultId = receipt.GetProperty("resultId").GetGuid();
        var timing = receipt.GetProperty("timing");
        Assert.True(timing.GetProperty("syncLate").GetBoolean());
        Assert.Equal(JsonValueKind.Null, timing.GetProperty("workLate").ValueKind);
        using var repeated = await PostAsync(crew, url, batch with { batchId = Guid.NewGuid() }, Guid.NewGuid());
        var replay = Assert.Single((await ReadBodyAsync(repeated, HttpStatusCode.OK)).GetProperty("receipts").EnumerateArray());
        Assert.Equal(resultId, replay.GetProperty("resultId").GetGuid());
        Assert.Equal(timing.GetProperty("receivedAt").GetDateTimeOffset(), replay.GetProperty("timing").GetProperty("receivedAt").GetDateTimeOffset());

        var results = root + "/results";
        var pending = Assert.Single((await pm.GetFromJsonAsync<JsonElement>(results + $"?taskId={seed.Task}"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal("PENDING_PM", pending.GetProperty("state").GetString());
        Assert.Equal(capture.RevisionId, pending.GetProperty("revisionId").GetGuid());
        Assert.Equal(start, pending.GetProperty("before").EnumerateArray()
            .Max(photo => photo.GetProperty("capture").GetProperty("capturedAt").GetDateTimeOffset()));
        Assert.Equal(finish, pending.GetProperty("after").EnumerateArray()
            .Max(photo => photo.GetProperty("capturedAt").GetDateTimeOffset()));
        var version = pending.GetProperty("version").GetString();
        using var reviewed = await PostAsync(pm, results + $"/{resultId}/review",
            new { decision = "ACCEPT", severity = "LOW", reason = "Verified photos" }, Guid.NewGuid(), $"\"{version}\"");
        Assert.Equal("ACCEPTED", (await ReadBodyAsync(reviewed, HttpStatusCode.OK)).GetProperty("state").GetString());
    }

    internal async Task<Seed> SeedAsync(RoadGuardDbContext db, Guid? device = null,
        OfflineDeviceKeys? signingKeys = null, bool offered = false)
    {
        if (await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
            """).SingleAsync() == 0)
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            await ExecuteSchemaAsync(db, "RC4-BE-B1.schema.sql");
            await CrewTaskRouteTestData.InstallSchema(db);
            await ExecuteSchemaAsync(db, "RC4-BE-B2.schema.sql");
            await ExecuteSchemaAsync(db, "RC4-BE-B3.schema.sql");
            await ExecuteSchemaAsync(db, "RC4-BE-B3.captures.sql");
            await tx.CommitAsync();
        }

        var now = DateTimeOffset.UtcNow;
        var manager = await fixture.CreateUserAsync($"m31-manager-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await fixture.CreateUserAsync($"m31-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Capture admission", null, null, null, null, now);
        var deviceId = device ?? Guid.NewGuid();
        using var generatedKeys = signingKeys is null ? OfflineDeviceKeys.Generate(crew.Id, deviceId.ToString("D")) : null;
        var keys = signingKeys ?? generatedKeys!;
        var registration = OfflineDeviceRegistration.Register(Guid.NewGuid(), project.Id, crew.Id, deviceId,
            1, UserRoleCode.RepairCrew, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey, now.AddHours(-6));
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, manager.Id, new DateOnly(2000, 1, 1)),
            new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                UserId = crew.Id,
                RoleCode = UserRoleCode.RepairCrew,
                Status = ProjectMemberStatus.Active,
                ValidFrom = new(2000, 1, 1)
            }, registration);
        await db.SaveChangesAsync();

        var task = Guid.NewGuid();
        var route = Guid.NewGuid();
        var draft = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var input = new CrewTaskCaptureAdmissionInput(Guid.NewGuid(), deviceId, Guid.NewGuid(), revision, Guid.NewGuid(),
            Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), "BEFORE", now.AddHours(-2), new string('a', 64));
        var json = "{}";
        var methods = "[]";
        var routeJson = JsonSerializer.Serialize(new
        {
            routeId = route,
            geometryVersion = "m31",
            centerline = new[] { new[] { 106.7, 10.77 }, new[] { 106.702, 10.77 } },
            sections = Array.Empty<object>(),
            warrantyEndsAt = now.AddDays(5)
        });
        var scopeJson = JsonSerializer.Serialize(new
        {
            defects = Array.Empty<object>(),
            targets = Array.Empty<object>(),
            evidence = Array.Empty<object>()
        });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskRoutes (ProjectId, Id, GeometryVersion, Centerline, WarrantyEndsAt)
            VALUES ({project.Id}, {route}, N'm31', N'[[106.7,10.77],[106.702,10.77]]', {now.AddDays(5)});
            INSERT INTO dbo.ProjectFastTrackPolicyDrafts (Id, ProjectId, CreatedAt, CreatedBy, Definition)
            VALUES ({draft}, {project.Id}, {now.AddHours(-5)}, {manager.Id}, {json});
            INSERT INTO dbo.ProjectFastTrackPolicyRevisions (Id, ProjectId, DraftId, RevisionNo, EffectiveAt, PublishedBy, Methods)
            VALUES ({revision}, {project.Id}, {draft}, 1, {now.AddHours(-5)}, {manager.Id}, {methods});
            INSERT INTO dbo.CrewTasks (Id, ProjectId, RouteId, Kind, State, EndsAt, CreatedAt, CreatedBy, RouteSnapshot,
                WorkScope, AssignmentId, CrewId, RevisionId, AssignedAt, AcceptedAt, DeviceRegistrationId, DeviceId, SnapshotId, TimeAnchorId)
            VALUES ({task}, {project.Id}, {route}, 'SURVEY', {(offered ? "OFFERED" : "ACCEPTED")},
                {now.AddHours(offered ? 1 : -1)}, {now.AddHours(-5)}, {manager.Id}, {routeJson}, {scopeJson},
                {input.AssignmentId}, {crew.Id}, {revision}, {now.AddHours(-4)},
                {(offered ? (DateTimeOffset?)null : now.AddHours(-3))}, {(offered ? (Guid?)null : registration.Id)},
                {(offered ? (Guid?)null : deviceId)}, {(offered ? (Guid?)null : input.SnapshotId)},
                {(offered ? (Guid?)null : input.TimeAnchorId)});
            INSERT INTO dbo.CrewTaskRouteHolds (ProjectId, RouteId, TaskId) VALUES ({project.Id}, {route}, {task});
            INSERT INTO dbo.ProjectFastTrackPolicyPins (TaskId, ProjectId, RevisionId, AssignedAt)
            VALUES ({task}, {project.Id}, {revision}, {now.AddHours(-4)})
            """);
        return new(project.Id, task, crew.Id, crew.Email!, manager.Email!, registration.Id, input);
    }

    private static async Task<Guid> SeedVerifiedSourceAsync(RoadGuardDbContext db, Seed seed, CrewTaskCaptureAdmissionInput input, bool hasGps = true, int round = 1)
    {
        var source = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskCaptureSources (Id, ProjectId, TaskId, AssignmentId, CrewId, RevisionId, DeviceRegistrationId,
                DeviceId, SnapshotId, TimeAnchorId, Round, OriginId, CaptureOriginId, ClientResultId, Purpose, ChecksumSha256,
                CapturedAt, Latitude, Longitude, AccuracyMeters, MediaType, SizeBytes, SignedPayloadSha256, RecordedAt)
            VALUES ({source}, {seed.Project}, {seed.Task}, {input.AssignmentId}, {seed.Crew}, {input.RevisionId},
                {seed.Registration}, {input.DeviceId}, {input.SnapshotId}, {input.TimeAnchorId}, {round}, {input.OriginId},
                {input.CaptureOriginId}, {input.ClientResultId}, {input.Purpose}, {input.ChecksumSha256}, {input.CapturedAt},
                {(hasGps ? 10.77 : (double?)null)}, {(hasGps ? 106.701 : (double?)null)}, {(hasGps ? 6d : (double?)null)},
                'image/jpeg', 1024, {new string('d', 64)}, {DateTimeOffset.UtcNow})
            """);
        return source;
    }

    internal static async Task<CrewResultPhotoInput> SeedUploadProofAsync(RoadGuardDbContext db, Seed seed, CrewTaskCaptureAdmissionInput input,
        UploadSessionStatus status, bool hasGps = true, int round = 1)
    {
        var source = await SeedVerifiedSourceAsync(db, seed, input, hasGps, round);
        var admission = Guid.NewGuid();
        var file = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var key = $"uploads/{file:N}";
        var session = UploadSession.Create(Guid.NewGuid(), file, seed.Crew, key, input.Purpose, "image/jpeg", 1024,
            input.ChecksumSha256, 1024, now.AddHours(1));
        db.AddRange(StoredFile.Create(file, key, "capture.jpg", "image/jpeg", 1024, input.ChecksumSha256, seed.Crew, now, null),
            FileScope.Create(Guid.NewGuid(), file, seed.Project, seed.Task, seed.Crew, input.Purpose, now), session);
        // Populate file verification facts for the M07 boundary in an isolated database.
        db.Entry(session).Property(row => row.Status).CurrentValue = status;
        await db.SaveChangesAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskCaptureAdmissions (Id, SourceId, AdmittedAt) VALUES ({admission}, {source}, {now});
            INSERT INTO dbo.CrewTaskCaptureUploads (AdmissionId, FileId) VALUES ({admission}, {file})
            """);
        return new(file, input.CaptureOriginId,
            hasGps ? new(10.77, 106.701, 6, input.CapturedAt) : null, input.CapturedAt);
    }

    private static async Task ExecuteSchemaAsync(RoadGuardDbContext db, string name) =>
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath(name)));

    private static Task<int> CountAdmissionsAsync(RoadGuardDbContext db, Guid project) =>
        db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskCaptureAdmissions a
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId WHERE s.ProjectId={project}
            """).SingleAsync();

    internal static async Task<HttpClient> LoginAsync(AuthenticationWebApplicationFactory factory, string email)
    {
        var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var login = await client.PostAsJsonAsync("/api/v1/auth/android/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var auth = await login.Content.ReadFromJsonAsync<JsonElement>();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", auth.GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<HttpResponseMessage> PostAsync<T>(HttpClient client, string path, T input, Guid key, string? version = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code)
    {
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(status, response.StatusCode);
        Assert.Equal(code, problem.GetProperty("code").GetString());
    }

    internal sealed record Seed(Guid Project, Guid Task, Guid Crew, string CrewEmail, string ManagerEmail, Guid Registration, CrewTaskCaptureAdmissionInput Capture);
}
