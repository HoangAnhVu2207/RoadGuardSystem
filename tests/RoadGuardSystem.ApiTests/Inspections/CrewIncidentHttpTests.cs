using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.Services.Offline;
using Xunit;
using static RoadGuardSystem.ApiTests.Inspections.CrewCaptureAdmissionHttpTests;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class CrewIncidentHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task UnrecoverableFastTrackKeepsRouteUntilPmConcludesSeparateConditionEvidence()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        var schema = CrewTaskRouteTestData.SchemaPath("RC4-PM11.schema.sql");
        if (File.Exists(schema))
        {
            var sql = await File.ReadAllTextAsync(schema);
            await db.Database.ExecuteSqlRawAsync(sql);
            await db.Database.ExecuteSqlRawAsync(sql);
        }

        var c = seed.Capture;
        var defectId = Guid.NewGuid();
        var assigned = JsonSerializer.Serialize(new[] { new { defectId, code = "POTHOLE",
            point = new { latitude = 10.77, longitude = 106.701, accuracyMeters = 6 }, photoFileIds = Array.Empty<Guid>(), severity = "LOW" } });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET Kind='MEASURE', WorkScope=JSON_MODIFY(WorkScope, '$.defects', JSON_QUERY({assigned}))
            WHERE Id={seed.Task}
            """);

        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        using var pm = await LoginAsync(factory, seed.ManagerEmail);
        var task = $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}";
        var root = task + "/incidents";
        var measurementId = Guid.NewGuid();
        var repairId = Guid.NewGuid();
        var before = new CrewResultPhotoInput[3];
        for (var i = 0; i < before.Length; i++)
            before[i] = await SeedUploadProofAsync(db, seed, c with
            {
                ClientResultId = measurementId,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ChecksumSha256 = new string((char)('1' + i), 64)
            }, UploadSessionStatus.Verified);
        var measurements = new { lengthMm = 300, widthMm = 200, depthMm = 30 };
        var measured = await Batch(Guid.NewGuid(), new
        {
            clientResultId = measurementId,
            kind = "OBSERVATION",
            defectId,
            code = "POTHOLE",
            measurements,
            before
        });
        var resultId = measured.GetProperty("receipts")[0].GetProperty("resultId").GetGuid();

        var batchId = Guid.NewGuid();
        var after = Enumerable.Range(0, 3).Select(_ => new { fileId = Guid.NewGuid(), captureOriginId = Guid.NewGuid() }).ToArray();
        var report = new
        {
            c.AssignmentId,
            c.DeviceId,
            round = 1,
            batchId,
            clientResultId = repairId,
            reason = "BEFORE_FILE_CORRUPTED",
            beforeCaptureOriginIds = before.Select(p => p.CaptureOriginId).ToArray()
        };
        var mismatchedBatch = Guid.NewGuid();
        var mismatchedBefore = before.Select(photo => photo with { FileId = Guid.NewGuid() }).ToArray();
        var mismatched = await Batch(mismatchedBatch, new
        {
            clientResultId = repairId,
            kind = "FAST_TRACK",
            defectId,
            code = "POTHOLE",
            measurements,
            before = mismatchedBefore,
            after,
            performedAt = c.CapturedAt,
            finishedAt = c.CapturedAt.AddMinutes(1)
        });
        Assert.Equal("CHECK_BEFORE_SOURCE", mismatched.GetProperty("receipts")[0].GetProperty("recoveryAction").GetString());
        var currentProgress = await crew.GetFromJsonAsync<JsonElement>(task + "/progress");
        using var recoverable = await PostAsync(crew, root, report with { batchId = mismatchedBatch }, Guid.NewGuid(), Tag(currentProgress));
        await AssertProblemAsync(recoverable, HttpStatusCode.UnprocessableEntity, "incident_source_unavailable");

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.UploadSessions SET [Status]={(int)UploadSessionStatus.Failed} WHERE FileId={before[0].FileId}
            """);
        var rejected = await Batch(batchId, new
        {
            clientResultId = repairId,
            kind = "FAST_TRACK",
            defectId,
            code = "POTHOLE",
            measurements,
            before,
            after,
            performedAt = c.CapturedAt,
            finishedAt = c.CapturedAt.AddMinutes(1)
        });
        Assert.Equal("REJECTED", rejected.GetProperty("receipts")[0].GetProperty("status").GetString());

        var progress = await crew.GetFromJsonAsync<JsonElement>(task + "/progress");
        using var reported = await PostAsync(crew, root, report, Guid.NewGuid(), Tag(progress));
        var opened = await Body(reported, HttpStatusCode.Created);
        Assert.Equal("OPEN", opened.GetProperty("state").GetString());
        Assert.True(opened.GetProperty("beforeLockProven").GetBoolean());
        var incident = opened.GetProperty("incidentId").GetGuid();
        var url = root + $"/{incident}";
        var current = await pm.GetFromJsonAsync<JsonElement>(task);
        Assert.Equal(incident, Assert.Single(current.GetProperty("incidents").EnumerateArray()).GetProperty("incidentId").GetGuid());

        var complete = new CrewTaskCompleteInput(c.AssignmentId, [resultId], false, null, DateTimeOffset.UtcNow);
        progress = await crew.GetFromJsonAsync<JsonElement>(task + "/progress");
        using var blocked = await PostAsync(crew, task + "/complete", complete, Guid.NewGuid(), Tag(progress));
        await AssertProblemAsync(blocked, HttpStatusCode.Conflict, "results_missing");

        using var wrongRole = await PostAsync(crew, url + "/request-verification", new { reason = "Xác minh" }, Guid.NewGuid(), Tag(opened));
        await AssertProblemAsync(wrongRole, HttpStatusCode.Forbidden, "access_forbidden");
        using var requested = await PostAsync(pm, url + "/request-verification", new { reason = "Xác minh" }, Guid.NewGuid(), Tag(opened));
        var request = await Body(requested, HttpStatusCode.OK);
        var attempt = request.GetProperty("verificationAttemptId").GetGuid();
        using var stale = await PostAsync(pm, url + "/request-verification", new { reason = "Mốc cũ" }, Guid.NewGuid(), Tag(opened));
        await AssertProblemAsync(stale, HttpStatusCode.PreconditionFailed, "concurrency_conflict");
        var mutated = await Batch(Guid.NewGuid(), new
        {
            clientResultId = repairId,
            kind = "FAST_TRACK",
            localDefectId = Guid.NewGuid(),
            code = "POTHOLE",
            measurements,
            before,
            after,
            performedAt = c.CapturedAt,
            finishedAt = c.CapturedAt.AddMinutes(1)
        });
        Assert.Equal("photo_set_locked", mutated.GetProperty("receipts")[0].GetProperty("code").GetString());

        var photos = new CrewResultPhotoInput[3];
        for (var i = 0; i < photos.Length; i++)
            photos[i] = await SeedUploadProofAsync(db, seed, c with
            {
                ClientResultId = attempt,
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                Purpose = "CURRENT_CONDITION",
                CapturedAt = DateTimeOffset.UtcNow,
                ChecksumSha256 = new string((char)('4' + i), 64)
            }, UploadSessionStatus.Verified);
        var submit = new { c.AssignmentId, c.DeviceId, verificationAttemptId = attempt, photos };
        using var tooFew = await PostAsync(crew, url + "/submit-verification", submit with { photos = photos[..2] }, Guid.NewGuid(), Tag(request));
        await AssertProblemAsync(tooFew, HttpStatusCode.UnprocessableEntity, "photo_set_incomplete");
        using var submitted = await PostAsync(crew, url + "/submit-verification", submit, Guid.NewGuid(), Tag(request));
        var submittedBody = await Body(submitted, HttpStatusCode.OK);

        var decision = new { decision = "CONDITION_REPAIRED", reason = "Đối chiếu đủ vị trí và vật mốc" };
        var key = Guid.NewGuid();
        using var concluded = await PostAsync(pm, url + "/conclude", decision, key, Tag(submittedBody));
        var final = await Body(concluded, HttpStatusCode.OK);
        Assert.Equal("CONCLUDED", final.GetProperty("state").GetString());
        using var replayed = await PostAsync(pm, url + "/conclude", decision, key, Tag(submittedBody));
        Assert.Equal(final.GetRawText(), (await Body(replayed, HttpStatusCode.OK)).GetRawText());
        using var duplicate = await PostAsync(pm, url + "/conclude", decision, Guid.NewGuid(), Tag(final));
        await AssertProblemAsync(duplicate, HttpStatusCode.Conflict, "incident_state_conflict");
        Assert.Equal(0, await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.CrewTaskResults WHERE TaskId={seed.Task} AND Kind='FAST_TRACK'
            """).SingleAsync());

        progress = await crew.GetFromJsonAsync<JsonElement>(task + "/progress");
        var ids = progress.GetProperty("receivedIds").EnumerateArray().Select(id => id.GetGuid()).ToArray();
        Assert.Equal(2, ids.Length);
        Assert.Contains(incident, ids);
        using var completed = await PostAsync(crew, task + "/complete",
            complete with { ResultIds = ids, FinishedAt = DateTimeOffset.UtcNow }, Guid.NewGuid(), Tag(progress));
        Assert.True((await Body(completed, HttpStatusCode.OK)).GetProperty("routeReleased").GetBoolean());

        async Task<JsonElement> Batch(Guid id, object entry)
        {
            using var response = await PostAsync(crew, task + "/result-batches", new
            {
                c.AssignmentId,
                c.DeviceId,
                c.SnapshotId,
                c.RevisionId,
                c.TimeAnchorId,
                batchId = id,
                entries = new[] { entry }
            }, Guid.NewGuid());
            return await Body(response, HttpStatusCode.OK);
        }
    }

    [Fact]
    public async Task RetainedSignedManifestOpensIncidentWhenBeforeBytesWereNeverUploaded()
    {
        await using var db = fixture.CreateDbContext();
        var device = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(Guid.NewGuid(), device.ToString("D"));
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db, device, keys);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-PM11.schema.sql")));
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var project = $"/api/v1/projects/{seed.Project}";
        var task = project + $"/crew-tasks/{seed.Task}";
        var c = seed.Capture;
        var localDefectId = Guid.NewGuid();
        var originals = Enumerable.Range(0, 3).Select(i => c with
        {
            OriginId = Guid.NewGuid(),
            CaptureOriginId = Guid.NewGuid(),
            ChecksumSha256 = new string((char)('1' + i), 64)
        }).ToArray();
        var operations = originals.Select(input =>
        {
            var declaration = new CrewTaskCaptureDeclaration(c.RevisionId, c.TimeAnchorId, 1, c.ClientResultId,
                input.CaptureOriginId, "BEFORE", c.CapturedAt, 10.77, 106.701, 6, "image/jpeg", 1024, input.ChecksumSha256);
            return new OfflineOperationInput(3, input.OriginId, input.OriginId, "CREW_TASK_CAPTURE", seed.Crew,
                device, c.SnapshotId, seed.Task, c.AssignmentId, "AQAAAAAAAAA=",
                OfflineWorkflowEngine.CrewCaptureCoreHash(declaration), [], null, CrewCapture: declaration);
        }).ToArray();
        var syncId = Guid.NewGuid();
        var manifest = OfflineWorkflowEngine.CanonicalManifest(seed.Project, syncId, seed.Registration,
            operations.Select(OfflineWorkflowEngine.Describe).ToArray());
        using var synced = await PostAsync(crew, project + "/offline/sync",
            new OfflineSignedBatchInput(syncId, seed.Registration, operations, OfflinePackageAuthentication.SignClaim(manifest, keys)),
            Guid.NewGuid());
        await Body(synced, HttpStatusCode.OK);

        var before = new List<CrewResultPhotoInput>();
        foreach (var input in originals)
        {
            using var admitted = await PostAsync(crew, task + "/capture-admissions", input, Guid.NewGuid());
            var admissionId = (await Body(admitted, HttpStatusCode.Created)).GetProperty("admissionId").GetGuid();
            using var reserved = await PostAsync(crew, "/api/v1/offline/uploads", new
            {
                admissionId,
                input.CaptureOriginId,
                upload = new
                {
                    purpose = "BEFORE",
                    projectId = seed.Project,
                    targetId = seed.Task,
                    fileName = "before.jpg",
                    mediaType = "image/jpeg",
                    sizeBytes = 1024,
                    input.ChecksumSha256
                }
            }, Guid.NewGuid());
            var upload = await Body(reserved, HttpStatusCode.Created);
            before.Add(new(upload.GetProperty("fileId").GetGuid(), input.CaptureOriginId, null, null));
            using var cancelled = await crew.PostAsync($"/api/v1/uploads/{upload.GetProperty("id").GetGuid()}/cancel", null);
            Assert.Equal("FAILED", (await Body(cancelled, HttpStatusCode.OK)).GetProperty("status").GetString());
        }
        var after = new List<CrewResultPhotoInput>();
        for (var i = 0; i < 3; i++)
            after.Add(await SeedUploadProofAsync(db, seed, c with
            {
                Purpose = "AFTER",
                CapturedAt = c.CapturedAt.AddMinutes(1),
                OriginId = Guid.NewGuid(),
                CaptureOriginId = Guid.NewGuid(),
                ChecksumSha256 = new string((char)('7' + i), 64)
            },
                UploadSessionStatus.Verified, hasGps: false));
        var batchId = Guid.NewGuid();
        using var rejected = await PostAsync(crew, task + "/result-batches", new
        {
            c.AssignmentId,
            c.DeviceId,
            c.SnapshotId,
            c.RevisionId,
            c.TimeAnchorId,
            batchId,
            entries = new[] { new {
                c.ClientResultId, kind = "FAST_TRACK", localDefectId, code = "POTHOLE",
                measurements = new { lengthMm = 300, widthMm = 200, depthMm = 30 }, before, after,
                performedAt = c.CapturedAt, finishedAt = c.CapturedAt.AddMinutes(1) } }
        }, Guid.NewGuid());
        var receipt = (await Body(rejected, HttpStatusCode.OK)).GetProperty("receipts")[0];
        Assert.Equal("CHECK_BEFORE_SOURCE", receipt.GetProperty("recoveryAction").GetString());
        var lockScope = new CrewTaskBeforeLockScope(seed.Project, seed.Task, c.AssignmentId, seed.Crew, seed.Registration,
            device, c.SnapshotId, c.RevisionId, c.TimeAnchorId, 1, c.ClientResultId, null, localDefectId, null);
        var lockedAt = c.CapturedAt.AddSeconds(1);
        var claim = CrewTaskBeforeLock.CanonicalClaim(lockScope, lockedAt,
            operations.Select(item => new CrewTaskBeforeLockCapture(item.OriginId, item.CrewCapture!.CaptureOriginId,
                OfflineWorkflowEngine.EnvelopeHash(item))).ToArray());
        var proof = new CrewTaskBeforeLockProof(lockedAt, OfflinePackageAuthentication.SignClaim(claim, keys));
        var report = new CrewIncidentReportInput(c.AssignmentId, device, 1, batchId, c.ClientResultId,
            "BEFORE_FILE_LOST", before.Select(p => p.CaptureOriginId).ToArray(), proof);
        var version = Tag(await crew.GetFromJsonAsync<JsonElement>(task + "/progress"));
        using var wrongDevice = await PostAsync(crew, task + "/incidents", report with { DeviceId = Guid.NewGuid() }, Guid.NewGuid(), version);
        await AssertProblemAsync(wrongDevice, HttpStatusCode.Conflict, "assignment_revoked");
        using var badSignature = await PostAsync(crew, task + "/incidents",
            report with { BeforeLock = proof with { Signature = Convert.ToBase64String(new byte[64]) } }, Guid.NewGuid(), version);
        await AssertProblemAsync(badSignature, HttpStatusCode.UnprocessableEntity, "incident_lock_invalid");
        using var incident = await PostAsync(crew, task + "/incidents", report, Guid.NewGuid(), version);
        Assert.True((await Body(incident, HttpStatusCode.Created)).GetProperty("beforeLockProven").GetBoolean());
    }

    private static string Tag(JsonElement body) => $"\"{body.GetProperty("version").GetString()}\"";

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string url, object body, Guid key,
        string? version = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key.ToString("D"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await client.SendAsync(request);
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string code) =>
        Assert.Equal(code, (await Body(response, status)).GetProperty("code").GetString());

    private static async Task<JsonElement> Body(HttpResponseMessage response, HttpStatusCode status)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"Expected {status}, got {response.StatusCode}: {raw}");
        return JsonSerializer.Deserialize<JsonElement>(raw);
    }
}
