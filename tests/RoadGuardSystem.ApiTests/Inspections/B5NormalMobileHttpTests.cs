using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class B5NormalMobileUnconfiguredStoreHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task RefusesToReadNormalPackageProgressWithoutItsRoundStore()
    {
        await using var db = sql.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTasks SET Kind='NORMAL', PackageId={Guid.NewGuid()} WHERE Id={seed.Task}
            """);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var crew = await CrewCaptureAdmissionHttpTests.LoginAsync(factory, seed.CrewEmail);
        using var response = await crew.GetAsync($"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}/progress?assignmentId={seed.Capture.AssignmentId}");
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.ServiceUnavailable, body);
    }
}

public sealed class B5NormalMobileHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task NormalVerificationReceiptsStayOutOfStandaloneResultReview(bool reviewDirectly)
    {
        await using var db = sql.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var mixed = await SeedMixedRoundAsync(db, seed);
        var verificationId = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,
                VerificationTargetId,Kind,PointId,ResultJson,State,ReceivedAt)
            SELECT {verificationId},ProjectId,TaskId,AssignmentId,Round,{Guid.NewGuid()},PayloadHash,{mixed.Verify},
                {mixed.Point},'VERIFICATION',{mixed.Point},ResultJson,'PENDING_PM',ReceivedAt
            FROM dbo.CrewTaskResults WHERE Id={mixed.Unrelated};

            UPDATE dbo.NormalRepairRoundItems SET ResultId={verificationId}
            WHERE TaskId={seed.Task} AND Round=2 AND DefectId={mixed.Verify};
            """);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        var root = $"/api/v1/projects/{seed.Project}/results";
        if (!reviewDirectly)
        {
            using var listing = await pm.GetAsync($"{root}?taskId={seed.Task}");
            var visible = Assert.Single((await BodyAsync(listing)).GetProperty("items").EnumerateArray());
            Assert.Equal(mixed.Unrelated, visible.GetProperty("resultId").GetGuid());
            Assert.True(visible.GetProperty("canReview").GetBoolean());
            return;
        }

        using var review = await PostAsync(pm, $"{root}/{verificationId}/review", new { decision = "ACCEPT", reason = "" },
            "\"AAAAAAAAAAE=\"");
        Assert.Equal(HttpStatusCode.NotFound, review.StatusCode);
        Assert.Equal("PENDING_PM", await db.Database.SqlQuery<string>($"""
            SELECT State AS [Value] FROM dbo.CrewTaskResults WHERE Id={verificationId}
            """).SingleAsync());
    }

    [Fact]
    public async Task ReworkAndVerificationShareOneRoundAndSubmitOnlyItsRequiredReceipts()
    {
        await using var db = sql.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var mixed = await SeedMixedRoundAsync(db, seed);
        var c = seed.Capture;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var crew = await CrewCaptureAdmissionHttpTests.LoginAsync(factory, seed.CrewEmail);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        var task = $"/api/v1/projects/{seed.Project}/crew-tasks/{seed.Task}";
        var query = $"?assignmentId={c.AssignmentId}";
        var bundle = await crew.GetFromJsonAsync<JsonElement>(task + "/bundle" + query);
        var repair = Assert.Single(bundle.GetProperty("approvedItems").EnumerateArray());
        Assert.Equal(mixed.Rework, repair.GetProperty("defectId").GetGuid());
        Assert.Equal("Concrete patch", repair.GetProperty("method").GetString());
        Assert.True(repair.GetProperty("feasible").GetBoolean());
        Assert.Equal("CLEAN", Assert.Single(repair.GetProperty("checkIds").EnumerateArray()).GetString());
        var target = Assert.Single(bundle.GetProperty("verificationTargets").EnumerateArray());
        Assert.Equal(mixed.Verify, target.GetProperty("defectId").GetGuid());
        Assert.Equal(mixed.Point, target.GetProperty("pointId").GetGuid());
        Assert.Equal(mixed.PriorRepair, target.GetProperty("sourceResultId").GetGuid());
        Assert.Equal("Photo blurred", target.GetProperty("reason").GetString());
        Assert.Equal(2, bundle.GetProperty("round").GetInt32());

        var prior = await crew.GetFromJsonAsync<JsonElement>(task + "/progress" + query + "&round=1");
        Assert.True(prior.GetProperty("submitted").GetBoolean());
        Assert.Equal(2, prior.GetProperty("nextRound").GetInt32());
        using var initialProgress = await crew.GetAsync(task + "/progress" + query);
        var initial = await BodyAsync(initialProgress);
        Assert.False(initial.GetProperty("submitted").GetBoolean());
        Assert.Equal(mixed.Rework, Assert.Single(initial.GetProperty("pendingDefectIds").EnumerateArray()).GetGuid());
        Assert.Equal(mixed.Point, Assert.Single(initial.GetProperty("pendingVerificationTargetIds").EnumerateArray()).GetGuid());

        var verificationClient = Guid.NewGuid();
        var started = DateTimeOffset.UtcNow.AddMinutes(-35);
        var verification = await PhotosAsync(verificationClient, "BEFORE", started, 3);
        var correctVerify = new
        {
            clientResultId = verificationClient,
            kind = "VERIFICATION",
            verificationTargetId = mixed.Point,
            round = 2,
            before = verification
        };
        using var oldRound = await Batch(correctVerify with { round = 1 });
        Assert.Equal("validation_error", await ReceiptCodeAsync(oldRound));
        using var crossDefect = await Batch(new
        {
            correctVerify.clientResultId,
            correctVerify.kind,
            correctVerify.verificationTargetId,
            correctVerify.round,
            correctVerify.before,
            defectId = mixed.Rework
        });
        Assert.Equal("validation_error", await ReceiptCodeAsync(crossDefect));
        using var validVerification = await Batch(correctVerify);
        var verified = Assert.Single((await BodyAsync(validVerification)).GetProperty("receipts").EnumerateArray());
        Assert.Equal("ACCEPTED", verified.GetProperty("status").GetString());
        Assert.Equal(mixed.Verify, verified.GetProperty("defectId").GetGuid());
        var verificationId = verified.GetProperty("resultId").GetGuid();
        using var proof = JsonDocument.Parse(await db.Database.SqlQuery<string>($"""
            SELECT ResultJson AS [Value] FROM dbo.CrewTaskResults WHERE Id={verificationId}
            """).SingleAsync());
        var photoReferences = proof.RootElement.GetProperty("evidenceRefs").EnumerateArray().ToArray();
        var preview = $"/api/v1/projects/{seed.Project}/evidence/{photoReferences[0].GetProperty("fileId").GetGuid()}";
        var previewSource = photoReferences[0].GetProperty("sourceId").GetGuid();
        var otherPhotoSource = photoReferences[1].GetProperty("sourceId").GetGuid();
        using var beforeSubmission = await pm.GetAsync($"{preview}?sourceId={previewSource}");
        Assert.Equal(HttpStatusCode.Forbidden, beforeSubmission.StatusCode);

        var lateFinish = DateTimeOffset.UtcNow.AddMinutes(-20);
        using var premature = await PostAsync(crew, task + "/submit-normal",
            new { c.AssignmentId, round = 2, resultIds = new[] { verificationId }, finishedAt = lateFinish },
            initialProgress.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.Conflict, premature.StatusCode);

        var repairClient = Guid.NewGuid();
        var before = await PhotosAsync(repairClient, "BEFORE", started, 3);
        var after = await PhotosAsync(repairClient, "AFTER", started.AddMinutes(10), 3);
        using var repaired = await Batch(new
        {
            clientResultId = repairClient,
            kind = "NORMAL",
            defectId = mixed.Rework,
            round = 2,
            before,
            after,
            performedAt = started,
            finishedAt = started.AddMinutes(8)
        });
        var repairReceipt = Assert.Single((await BodyAsync(repaired)).GetProperty("receipts").EnumerateArray());
        Assert.Equal("ACCEPTED", repairReceipt.GetProperty("status").GetString());
        var repairId = repairReceipt.GetProperty("resultId").GetGuid();

        using var ready = await crew.GetAsync(task + "/progress" + query);
        var readyBody = await BodyAsync(ready);
        Assert.False(readyBody.GetProperty("submitted").GetBoolean());
        Assert.Equal(new[] { repairId, verificationId }.Order(), readyBody.GetProperty("requiredResultIds").EnumerateArray()
            .Select(value => value.GetGuid()).Order());
        var tag = ready.Headers.ETag!.Tag;
        using var includesFastTrack = await PostAsync(crew, task + "/submit-normal",
            new { c.AssignmentId, round = 2, resultIds = new[] { repairId, verificationId, mixed.Unrelated }, finishedAt = lateFinish }, tag);
        Assert.Equal(HttpStatusCode.Conflict, includesFastTrack.StatusCode);
        using var wrongCommand = await PostAsync(crew, task + "/complete",
            new { c.AssignmentId, resultIds = new[] { repairId, verificationId }, zeroFindings = false, finishedAt = lateFinish }, tag);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongCommand.StatusCode);

        var input = new
        {
            c.AssignmentId,
            round = 2,
            resultIds = new[] { repairId, verificationId },
            finishedAt = lateFinish,
            lateReason = "Mất mạng"
        };
        var key = Guid.NewGuid();
        using var submitted = await PostAsync(crew, task + "/submit-normal", input, tag, key);
        var sent = await BodyAsync(submitted);
        Assert.True(sent.GetProperty("normalReviewReady").GetBoolean());
        Assert.False(sent.GetProperty("routeReleased").GetBoolean());
        Assert.True(sent.GetProperty("timing").GetProperty("syncLate").GetBoolean());
        Assert.Equal("Mất mạng", sent.GetProperty("timing").GetProperty("lateReason").GetString());
        using var permittedPreview = await pm.GetAsync($"{preview}?sourceId={previewSource}");
        Assert.Equal("image/jpeg", (await BodyAsync(permittedPreview)).GetProperty("mediaType").GetString());
        using var mismatchedPreview = await pm.GetAsync($"{preview}?sourceId={otherPhotoSource}");
        Assert.Equal(HttpStatusCode.Forbidden, mismatchedPreview.StatusCode);
        using var replay = await PostAsync(crew, task + "/submit-normal", input, tag, key);
        Assert.Equal(sent.GetRawText(), (await BodyAsync(replay)).GetRawText());
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        var progress = await crew.GetFromJsonAsync<JsonElement>(task + "/progress" + query);
        Assert.True(progress.GetProperty("submitted").GetBoolean());
        Assert.False(progress.GetProperty("routeReleased").GetBoolean());

        var counts = await db.Database.SqlQuery<int>($"""
            SELECT COUNT(*) AS [Value] FROM dbo.NormalRepairRoundItems
            WHERE TaskId={seed.Task} AND Round=2 AND ResultId IN ({repairId},{verificationId})
            """).SingleAsync();
        Assert.Equal(2, counts);
        Assert.Equal(seed.Task, await db.Database.SqlQuery<Guid>($"""
            SELECT TaskId AS [Value] FROM dbo.CrewTaskRouteHolds WHERE ProjectId={seed.Project}
            """).SingleAsync());

        Task<HttpResponseMessage> Batch(object entry) => PostAsync(crew, task + "/result-batches",
            new { c.AssignmentId, c.DeviceId, c.SnapshotId, c.RevisionId, c.TimeAnchorId, batchId = Guid.NewGuid(), entries = new[] { entry } });

        async Task<CrewResultPhotoInput[]> PhotosAsync(Guid clientResult, string purpose, DateTimeOffset capturedAt, int count)
        {
            var photos = new CrewResultPhotoInput[count];
            for (var index = 0; index < photos.Length; index++)
            {
                var origin = Guid.NewGuid();
                photos[index] = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, seed, c with
                {
                    OriginId = origin,
                    CaptureOriginId = Guid.NewGuid(),
                    ClientResultId = clientResult,
                    Purpose = purpose,
                    CapturedAt = capturedAt,
                    ChecksumSha256 = origin.ToString("N") + origin.ToString("N")
                }, UploadSessionStatus.Verified, round: 2);
            }
            return photos;
        }
    }

    private static async Task<MixedRound> SeedMixedRoundAsync(RoadGuardDbContext db, CrewCaptureAdmissionHttpTests.Seed seed)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync())
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        await FixedDefectCatalogFixture.SeedAsync(db);
        var route = await db.Database.SqlQuery<Guid>($"SELECT RouteId AS [Value] FROM dbo.CrewTasks WHERE Id={seed.Task}").SingleAsync();
        var manager = await db.Users.Where(user => user.Email == seed.ManagerEmail).Select(user => user.Id).SingleAsync();
        var now = DateTimeOffset.UtcNow;
        var section = (await CrewTaskRouteTestData.SeedSections(db, seed.Project))[0];
        await CrewTaskRouteTestData.InsertSection(db, seed.Project, route, 0, section);
        var defects = new[] { Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid() };
        foreach (var id in defects)
            db.Defects.Add(Defect.Create(id, seed.Project, section.VersionId, null, "POTHOLE", null,
                DefectSeverity.Low, DefectStatus.Open, new Point(610000, 1190000) { SRID = 32648 }, now.AddDays(-1)));
        await db.SaveChangesAsync();

        var scope = JsonSerializer.Serialize(new
        {
            defects = defects.Select(id => new CrewTaskDefect(id, "POTHOLE", new(10.77, 106.701, null), [], "LOW")).ToArray(),
            targets = Array.Empty<CrewTaskTarget>(),
            evidence = Array.Empty<CrewTaskEvidence>()
        }, Json);
        var package = Guid.NewGuid();
        var plan = Guid.NewGuid();
        var due = now.AddHours(-1);
        var previousDue = now.AddHours(-2);
        var firstSubmission = now.AddHours(-1.75);
        var point = Guid.NewGuid();
        var accepted = now.AddHours(-3);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,TaskId,State,CreatedAt)
            VALUES ({package},{seed.Project},{route},{seed.Task},'DISPATCHED',{now.AddHours(-4)});
            INSERT dbo.NormalRepairPlanRevisions (Id,PackageId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
            VALUES ({plan},{package},'APPROVED','m31','[]',{manager},{now.AddHours(-4)});
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={plan} WHERE Id={package};
            UPDATE dbo.CrewTasks SET Kind='NORMAL', PackageId={package}, Round=2, EndsAt={due}, WorkScope={scope}
            WHERE Id={seed.Task};
            INSERT dbo.NormalRepairRounds (TaskId,Round,DueAt,SubmittedAt,NextDueAt)
            VALUES ({seed.Task},1,{previousDue},{firstSubmission},{due});
            INSERT dbo.NormalRepairRounds (TaskId,Round,DueAt) VALUES ({seed.Task},2,{due});
            """);

        var priorAttempts = Enumerable.Range(0, defects.Length).Select(_ => Guid.NewGuid()).ToArray();
        var priorResults = Enumerable.Range(0, defects.Length).Select(_ => Guid.NewGuid()).ToArray();
        for (var index = 0; index < defects.Length; index++)
        {
            var id = defects[index];
            var decision = index switch { 0 => "ACCEPT", 1 => "REWORK", _ => "VERIFY_AGAIN" };
            string? reason = index switch { 0 => null, 1 => "Patch needs rework", _ => "Photo blurred" };
            await InsertCrewResult(priorResults[index], id, index == 2 ? point : Guid.NewGuid(), 1, "NORMAL");
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.NormalRepairPlanItems (RevisionId,PackageId,DefectId,RoadSectionVersionId,Method,CheckIds,Decision)
                VALUES ({plan},{package},{id},{section.VersionId},N'Concrete patch',N'["CLEAN"]','PASS');
                INSERT dbo.NormalRepairRoundItems (TaskId,Round,DefectId,AttemptId,Kind,ResultId,Decision,Reason,ReviewedAt,ReviewedBy)
                VALUES ({seed.Task},1,{id},{priorAttempts[index]},'NORMAL',{priorResults[index]},{decision},{reason},{firstSubmission},{manager});
                """);
        }

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairRoundItems (TaskId,Round,DefectId,AttemptId,Kind,PreviousAttemptId)
            VALUES ({seed.Task},2,{defects[1]},{Guid.NewGuid()},'NORMAL',{priorAttempts[1]});
            INSERT dbo.NormalRepairRoundItems (TaskId,Round,DefectId,AttemptId,Kind,PreviousAttemptId,PointId,SourceResultId)
            VALUES ({seed.Task},2,{defects[2]},{Guid.NewGuid()},'VERIFICATION',{priorAttempts[2]},{point},{priorResults[2]});
            """);

        var unrelatedId = Guid.NewGuid();
        await InsertCrewResult(unrelatedId, Guid.NewGuid(), Guid.NewGuid(), 2, "FAST_TRACK");
        return new(defects[1], defects[2], point, priorResults[2], unrelatedId);

        Task InsertCrewResult(Guid resultId, Guid defectId, Guid pointId, int round, string kind)
        {
            var timing = new CrewResultTiming(round == 1 ? previousDue : due, null, accepted.AddMinutes(5), null, false);
            var resultJson = JsonSerializer.Serialize(new { evidenceRefs = Array.Empty<object>(), timing }, Json);
            return db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,
                    Kind,PointId,ResultJson,State,ReceivedAt)
                VALUES ({resultId},{seed.Project},{seed.Task},{seed.Capture.AssignmentId},{round},{Guid.NewGuid()},{new string('a', 64)},
                    {defectId},{kind},{pointId},{resultJson},'PENDING_PM',{accepted.AddMinutes(5)});
                """);
        }
    }

    private static async Task<string?> ReceiptCodeAsync(HttpResponseMessage response) =>
        Assert.Single((await BodyAsync(response)).GetProperty("receipts").EnumerateArray()).GetProperty("code").GetString();

    private static async Task<JsonElement> BodyAsync(HttpResponseMessage response)
    {
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"Expected success but received {(int)response.StatusCode}: {raw}");
        using var json = JsonDocument.Parse(raw);
        return json.RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> PostAsync(HttpClient crew, string path, object body, string? version = null, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (version is not null) request.Headers.TryAddWithoutValidation("If-Match", version);
        return await crew.SendAsync(request);
    }

    private sealed record MixedRound(Guid Rework, Guid Verify, Guid Point, Guid PriorRepair, Guid Unrelated);
}
