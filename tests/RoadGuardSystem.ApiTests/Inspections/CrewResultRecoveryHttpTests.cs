using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories;
using Xunit;
using static RoadGuardSystem.ApiTests.Inspections.CrewCaptureAdmissionHttpTests;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class CrewResultRecoveryHttpTests(AuthenticationSqlServerFixture fixture) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task PermanentPhotoErrorsOverridePendingVerificationAndNeverIdentifyOtherOwners()
    {
        await using var db = fixture.CreateDbContext();
        var fixtures = new CrewCaptureAdmissionHttpTests(fixture);
        var seed = await fixtures.SeedAsync(db);
        var other = await fixtures.SeedAsync(db);
        // Keep the Fast Track point on a covered section so a missing warranty cannot mask the GPS check.
        var sections = JsonSerializer.Serialize(new[] { new { fromM = 0, toM = 220, warrantyEndsAt = DateTimeOffset.UtcNow.AddDays(1) } });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET RouteSnapshot=JSON_MODIFY(RouteSnapshot, '$.sections', JSON_QUERY({sections}))
            WHERE Id={seed.Task}
            """);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var entries = new List<object>();
        var expected = new List<string>();
        foreach (var issue in new[] { "phase", "origin", "missing", "foreign", "failed", "time", "captureTime", "gps", "afterGps" })
        {
            var id = Guid.NewGuid();
            var before = await Photos(db, seed, id, UploadSessionStatus.Verifying);
            var last = before[2];
            before[2] = issue switch
            {
                "phase" => await Photo(db, seed, id, 4, UploadSessionStatus.Verified, "AFTER"),
                "origin" => last with { CaptureOriginId = Guid.NewGuid() },
                "missing" => last with { FileId = Guid.NewGuid() },
                "foreign" => await Photo(db, other, id, 4, UploadSessionStatus.Verifying),
                "failed" => await Photo(db, seed, id, 4, UploadSessionStatus.Failed),
                "time" => last with { CapturedAt = last.CapturedAt!.Value.AddSeconds(1) },
                "captureTime" => last with { Capture = last.Capture! with { CapturedAt = last.CapturedAt!.Value.AddSeconds(1) } },
                "gps" => last with { Capture = last.Capture! with { Latitude = 11 } },
                _ => last
            };
            if (issue == "afterGps")
            {
                var after = new CrewResultPhotoInput[3];
                for (var i = 0; i < after.Length; i++)
                    after[i] = await Photo(db, seed, id, i + 4, UploadSessionStatus.Verified, "AFTER");
                entries.Add(new
                {
                    clientResultId = id,
                    kind = "FAST_TRACK",
                    localDefectId = Guid.NewGuid(),
                    code = "POTHOLE",
                    before,
                    after,
                    performedAt = last.CapturedAt,
                    finishedAt = last.CapturedAt,
                    measurements = new { lengthMm = 200, widthMm = 100, depthMm = 10 }
                });
            }
            else entries.Add(Observation(id, before));
            expected.Add(issue switch
            {
                "gps" or "afterGps" => "gps_invalid",
                "time" or "captureTime" => "validation_error",
                _ => "photo_set_incomplete"
            });
        }

        var batch = await Batch(crew, seed, Guid.NewGuid(), entries.ToArray());
        var receipts = batch.GetProperty("receipts").EnumerateArray().ToArray();
        Assert.All(receipts, row => Assert.Equal("REJECTED", row.GetProperty("status").GetString()));
        Assert.Equal(expected, receipts.Select(row => row.GetProperty("code").GetString()));
        Assert.DoesNotContain(other.Crew.ToString(), batch.GetRawText());
        Assert.Empty((await Progress(crew, seed)).GetProperty("receivedIds").EnumerateArray());
    }

    [Fact]
    public async Task ActiveUploadsCanRetryButExpiredSessionsCannot()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        foreach (var state in new[] { UploadSessionStatus.Pending, UploadSessionStatus.Uploading })
        {
            var id = Guid.NewGuid();
            var photos = await Photos(db, seed, id, state);
            var row = Observation(id, photos);
            var active = await Batch(crew, seed, Guid.NewGuid(), row);
            Assert.Equal("RETRY", active.GetProperty("receipts")[0].GetProperty("status").GetString());
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.UploadSessions SET ExpiresAt={DateTimeOffset.UtcNow.AddMinutes(-1)}
                WHERE FileId={photos[0].FileId}
                """);
            var expired = await Batch(crew, seed, Guid.NewGuid(), row);
            var rejected = Assert.Single(expired.GetProperty("receipts").EnumerateArray());
            Assert.Equal("REJECTED", rejected.GetProperty("status").GetString());
            Assert.Equal("photo_set_incomplete", rejected.GetProperty("code").GetString());
        }
    }

    [Fact]
    public async Task NewBatchAfterVerificationSucceedsAndOldRetryReceiptsRemainRecoverable()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var id = Guid.NewGuid();
        var before = await Photos(db, seed, id, UploadSessionStatus.Verifying);
        var row = Observation(id, before);
        var first = Guid.NewGuid();
        var second = Guid.NewGuid();
        var third = Guid.NewGuid();
        var acceptedId = Guid.NewGuid();
        var complete = Observation(acceptedId, await Photos(db, seed, acceptedId, UploadSessionStatus.Verified));
        var bad = Observation(Guid.NewGuid(), before[..2]);
        var a = await Batch(crew, seed, first, complete, row, bad);
        var b = await Batch(crew, seed, second, row);
        Assert.Collection(a.GetProperty("receipts").EnumerateArray(),
            r => Assert.Equal("ACCEPTED", r.GetProperty("status").GetString()),
            r => Assert.Equal("RETRY", r.GetProperty("status").GetString()),
            r => Assert.Equal("REJECTED", r.GetProperty("status").GetString()));
        Assert.Equal("RETRY", b.GetProperty("receipts")[0].GetProperty("status").GetString());
        Assert.Equal("file_not_ready", b.GetProperty("receipts")[0].GetProperty("code").GetString());
        var upload = await db.UploadSessions.SingleAsync(s => s.FileId == before[0].FileId);
        upload.MarkVerified();
        await db.SaveChangesAsync();
        var c = await Batch(crew, seed, third, row);
        var receipt = Assert.Single(c.GetProperty("receipts").EnumerateArray());
        Assert.Equal("ACCEPTED", receipt.GetProperty("status").GetString());
        Assert.Equal(id, receipt.GetProperty("clientResultId").GetGuid());
        var progress = await Progress(crew, seed);
        Assert.Equal(2, progress.GetProperty("receivedIds").GetArrayLength());
        Assert.Contains(receipt.GetProperty("resultId").GetGuid(), progress.GetProperty("receivedIds").EnumerateArray().Select(r => r.GetGuid()));
        foreach (var batch in new[] { a, b, c })
        {
            var recovered = Assert.Single(progress.GetProperty("batches").EnumerateArray(),
                item => item.GetProperty("batchId").GetGuid() == batch.GetProperty("batchId").GetGuid());
            Assert.Equal(batch.GetProperty("receipts").GetRawText(), recovered.GetProperty("receipts").GetRawText());
        }
        Assert.Equal(b.GetRawText(), (await Batch(crew, seed, second, row)).GetRawText());
    }

    [Fact]
    public async Task FieldProgressShowsOnlyUnverifiedAssignedPointsAndAgreesWithCompletion()
    {
        await using var db = fixture.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(fixture).SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(fixture.ConnectionString);
        using var crew = await LoginAsync(factory, seed.CrewEmail);
        var p1 = Guid.NewGuid();
        var p2 = Guid.NewGuid();
        var targets = JsonSerializer.Serialize(new[] { p1, p2 }.Select(pointId => new
        { pointId, sourceResultId = Guid.NewGuid(), point = new { latitude = 10.77, longitude = 106.701, accuracyMeters = 6 } }));
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET Kind='FIELD', WorkScope=JSON_MODIFY(WorkScope, '$.targets', JSON_QUERY({targets}))
                WHERE Id={seed.Task};
            """);
        using var wrongAssignment = await crew.GetAsync(Path(seed) + $"/progress?assignmentId={Guid.NewGuid()}");
        Assert.Equal(HttpStatusCode.Conflict, wrongAssignment.StatusCode);
        var initial = await Progress(crew, seed);
        Assert.Equal(new[] { p1, p2 }, initial.GetProperty("pendingVerificationTargetIds").EnumerateArray().Select(p => p.GetGuid()));
        var first = await Verify(p1);
        // A result for P2 in a different assignment or round cannot satisfy this trip.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskResults (Id, ProjectId, TaskId, AssignmentId, Round, ClientResultId, PayloadHash,
                VerificationTargetId, PointId, Kind, ResultJson, State, ReceivedAt)
            SELECT NEWID(), ProjectId, TaskId, other.Assignment, other.RoundNo, NEWID(), PayloadHash,
                {p2}, {p2}, Kind, ResultJson, State, ReceivedAt FROM dbo.CrewTaskResults
            CROSS JOIN (VALUES ({Guid.NewGuid()}, 1), ({seed.Capture.AssignmentId}, 2)) other(Assignment, RoundNo)
            WHERE Id={first};
            """);
        var progress = await Progress(crew, seed);
        Assert.Equal(p2, Assert.Single(progress.GetProperty("pendingVerificationTargetIds").EnumerateArray()).GetGuid());
        Assert.Empty(progress.GetProperty("requiredResultIds").EnumerateArray());
        var tag = $"\"{progress.GetProperty("version").GetString()}\"";
        var input = new CrewTaskCompleteInput(seed.Capture.AssignmentId, [first], false, null, DateTimeOffset.UtcNow);
        var rejected = await Post(crew, Path(seed) + "/complete", input, HttpStatusCode.Conflict, tag);
        Assert.Equal("results_missing", rejected.GetProperty("code").GetString());
        var second = await Verify(p2);
        Assert.Empty((await Progress(crew, seed)).GetProperty("pendingVerificationTargetIds").EnumerateArray());
        var finish = input with { ResultIds = [first, second] };
        var key = Guid.NewGuid();
        var completed = await Post(crew, Path(seed) + "/complete", finish, HttpStatusCode.OK, tag, key);
        Assert.True((await Progress(crew, seed)).GetProperty("submitted").GetBoolean());
        var replay = await Post(crew, Path(seed) + "/complete", finish, HttpStatusCode.OK, tag, key);
        Assert.Equal(completed.GetRawText(), replay.GetRawText());

        async Task<Guid> Verify(Guid pointId)
        {
            var id = Guid.NewGuid();
            var batch = await Batch(crew, seed, Guid.NewGuid(), new
            {
                clientResultId = id,
                kind = "VERIFICATION",
                verificationTargetId = pointId,
                before = await Photos(db, seed, id, UploadSessionStatus.Verified),
                outcome = "NO_DEFECT"
            });
            var receipt = Assert.Single(batch.GetProperty("receipts").EnumerateArray());
            Assert.Equal("ACCEPTED", receipt.GetProperty("status").GetString());
            return receipt.GetProperty("resultId").GetGuid();
        }
    }

    private static object Observation(Guid id, CrewResultPhotoInput[] before) =>
        new { clientResultId = id, kind = "OBSERVATION", localDefectId = Guid.NewGuid(), code = "POTHOLE", before };

    private static async Task<CrewResultPhotoInput[]> Photos(RoadGuardDbContext db, Seed seed, Guid id, UploadSessionStatus first) =>
        [await Photo(db, seed, id, 1, first), await Photo(db, seed, id, 2, UploadSessionStatus.Verified),
            await Photo(db, seed, id, 3, UploadSessionStatus.Verified)];

    private static Task<CrewResultPhotoInput> Photo(RoadGuardDbContext db, Seed seed, Guid id, int index,
        UploadSessionStatus status, string purpose = "BEFORE") =>
        SeedUploadProofAsync(db, seed, seed.Capture with
        {
            ClientResultId = id,
            OriginId = Guid.NewGuid(),
            CaptureOriginId = Guid.NewGuid(),
            Purpose = purpose,
            ChecksumSha256 = new string((char)('0' + index), 64)
        }, status);

    private static string Path(Seed seed) => $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}";

    private static Task<JsonElement> Progress(HttpClient crew, Seed seed) =>
        crew.GetFromJsonAsync<JsonElement>(Path(seed) + $"/progress?assignmentId={seed.Capture.AssignmentId}&round=1");

    private static Task<JsonElement> Batch(HttpClient crew, Seed seed, Guid batchId, params object[] entries)
    {
        var c = seed.Capture;
        return Post(crew, Path(seed) + "/result-batches", new
        {
            c.AssignmentId,
            c.DeviceId,
            c.SnapshotId,
            c.RevisionId,
            c.TimeAnchorId,
            batchId,
            entries
        }, HttpStatusCode.OK);
    }

    private static async Task<JsonElement> Post(HttpClient crew, string path, object input, HttpStatusCode status,
        string? tag = null, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (tag is not null) request.Headers.Add("If-Match", tag);
        using var response = await crew.SendAsync(request);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == status, $"{response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }
}
