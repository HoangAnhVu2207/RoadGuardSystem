using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Processing;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Services.Integration;
using Xunit;

namespace RoadGuardSystem.ApiTests.Defects;

public sealed class B4AiCandidateHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task MissingMissionProducerFailsClosedAndRequiresProjectManager()
    {
        await using var db = sql.CreateDbContext();
        var seed = await GenuineProtectedSource.Seed(db, sql);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == seed.Pm)).Email!);
        using var supervisor = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == seed.Supervisor)).Email!);
        var path = $"/api/v1/projects/{seed.Project}/ai-candidates";
        var query = $"{path}?missionId={Guid.NewGuid()}";

        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync(query)).StatusCode);
        var bad = await pm.GetAsync(path);
        Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        Assert.Equal("bad_request", (await bad.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var missing = await pm.GetAsync(query);
        Assert.Equal(HttpStatusCode.Conflict, missing.StatusCode);
        Assert.Equal("source_not_ready", (await missing.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await pm.PostAsJsonAsync($"{path}/{Guid.NewGuid()}/decision",
            new { decision = "DISMISS", targetDefectId = (Guid?)null, reason = "No damage" })).StatusCode);
    }

    [Fact]
    public async Task AssignedReportCannotReceiveAWholeReportDecision()
    {
        await B4VerificationSchema.EnsureAsync(sql);
        await using var db = sql.CreateDbContext();
        var seed = await GenuineProtectedSource.Seed(db, sql);
        var link = await db.Set<HuyDefectSourceLink>().SingleAsync(x => x.DefectId == seed.Defect);
        var report = link.ReportSourceId!.Value;
        var incident = await db.Set<HuyCaseReportLink>().SingleAsync(x => x.ReportId == report);
        db.Add(new ReporterVerificationPoint
        {
            Id = Guid.NewGuid(),
            CaseId = incident.CaseId,
            ReportId = report,
            ProjectId = seed.Project,
            RoadSectionVersionId = seed.Route,
            EvidenceId = Guid.NewGuid(),
            ReportVersion = "v1",
            Latitude = 10,
            Longitude = 105,
            AccuracyMeters = 1,
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
        var error = await Assert.ThrowsAsync<CaseWorkflowException>(() =>
            new CandidateDecisionRepository(db).LockSourceAsync(report, incident.CaseId, default));
        Assert.Equal("point_decision_required", error.Code);
    }
}

[Collection(AuthenticationApiFixture.Name)]
public sealed class B4AiCandidateHttpTestsWithMission(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task ScopedInboxDecisionsDoNotDuplicateDefectsOrApproveLabels()
    {
        await using var db = sql.CreateDbContext();
        var seed = await GenuineProtectedSource.Seed(db, sql);
        await B4VerificationSchema.EnsureAsync(sql);
        await CrewTaskRouteTestData.InstallSchema(db);
        var routeId = Guid.NewGuid();
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, routeId, "geometry", [(seed.Road, seed.Route)]);
        var mission = Guid.NewGuid();
        var proofs = await SeedFrames(db, seed, mission);
        var frames = proofs.Values.ToArray();
        var clipPin = await SeedClipPin(db, seed, routeId, mission, frames[0].SourceVideoFileId);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IAiCandidateFactsReader>();
            services.AddSingleton<IAiCandidateFactsReader>(new ProofReader(proofs));
        });
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == seed.Pm)).Email!);
        var path = $"/api/v1/projects/{seed.Project}/ai-candidates";
        var query = $"{path}?missionId={mission}";
        async Task<JsonElement> Read(string url)
        {
            var response = await pm.GetAsync(url);
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            return await response.Content.ReadFromJsonAsync<JsonElement>();
        }
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date);
        var density = $"/api/v1/projects/{seed.Project}/routes/{routeId}/density?from={today:yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}";
        Assert.Equal(0, (await Read(density)).GetProperty("distinctCount").GetInt32());
        var page = await Read(query + "&limit=2");
        var cursor = Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!);
        var second = await Read(query + "&limit=3&cursor=" + cursor);
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
        var items = page.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray())
            .ToDictionary(x => x.GetProperty("candidateId").GetGuid());
        Assert.Equal(5, items.Count);
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync($"{path}?missionId={Guid.NewGuid()}&cursor={cursor}")).StatusCode);
        Assert.DoesNotContain(frames[5].DetectionId, items.Keys);
        Assert.DoesNotContain(frames[6].DetectionId, items.Keys);
        foreach (var frame in frames.Take(5))
        {
            var item = items[frame.DetectionId];
            Assert.Equal(frame.FrameFileId, item.GetProperty("frameFileId").GetGuid());
            Assert.Equal(frame.TypeCode, item.GetProperty("code").GetString());
            Assert.Equal(10.1234567m, item.GetProperty("point").GetProperty("latitude").GetDecimal());
            Assert.NotEqual(frame.DetectionId, item.GetProperty("sourceId").GetGuid());
        }

        var operations = $"/api/v1/projects/{seed.Project}/operations/ai-candidates";
        var exact = Assert.Single((await Read($"{operations}?search={frames[0].DetectionId}&sourceStatus=READY&decision=UNDECIDED"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(mission, exact.GetProperty("missionId").GetGuid());
        Assert.True(exact.GetProperty("canDecide").GetBoolean());
        var trace = exact.GetProperty("trace");
        Assert.Equal(clipPin.ClipId, trace.GetProperty("clipId").GetGuid());
        Assert.Equal(clipPin.LegId, trace.GetProperty("legId").GetGuid());
        Assert.Equal(1, trace.GetProperty("clipGeneration").GetInt32());
        Assert.Equal("EPSG:4326", trace.GetProperty("coordinateSystem").GetString());
        Assert.Equal("geometry", trace.GetProperty("geometryVersion").GetString());
        Assert.Equal(.2m, trace.GetProperty("boundingBox").GetProperty("width").GetDecimal());
        Assert.Equal(frames[0].TimestampMs, trace.GetProperty("timestampMs").GetInt64());

        var inconsistent = Assert.Single((await Read($"{operations}?search={frames[5].DetectionId}&sourceStatus=SOURCE_NOT_READY"))
            .GetProperty("items").EnumerateArray());
        Assert.False(inconsistent.GetProperty("canDecide").GetBoolean());
        Assert.False(inconsistent.TryGetProperty("trace", out var unavailable) && unavailable.ValueKind == JsonValueKind.Object);
        using var supervisor = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == seed.Supervisor)).Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisor.GetAsync(operations)).StatusCode);

        var sourceId = items[frames[0].DetectionId].GetProperty("sourceId").GetGuid();
        var evidencePath = $"/api/v1/projects/{seed.Project}/evidence";
        var preview = await Read($"{evidencePath}/{frames[0].FrameFileId}?sourceId={sourceId}");
        Assert.Equal("image/jpeg", preview.GetProperty("mediaType").GetString());
        Assert.DoesNotContain("private/", preview.GetProperty("contentUrl").GetString()!);
        var wrongFrame = await pm.GetAsync($"{evidencePath}/{frames[1].FrameFileId}?sourceId={sourceId}");
        Assert.Equal(HttpStatusCode.Forbidden, wrongFrame.StatusCode);
        Assert.Equal("evidence_forbidden", (await wrongFrame.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());

        var confirm = new
        {
            decision = "CONFIRM",
            targetDefectId = (Guid?)null,
            reason = "Visible damage",
            classification = new { defectTypeCode = "POTHOLE", severity = "HIGH" }
        };
        var dismiss = new { decision = "DISMISS", targetDefectId = (Guid?)null, reason = "No damage" };
        async Task<HttpResponseMessage> Post(int index, object body, Guid? key = null, string? version = null)
        {
            var id = frames[index].DetectionId;
            using var request = new HttpRequestMessage(HttpMethod.Post, $"{path}/{id}/decision") { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
            request.Headers.Add("If-Match", $"\"{version ?? items[id].GetProperty("version").GetString()}\"");
            return await pm.SendAsync(request);
        }
        async Task<JsonElement> Success(HttpResponseMessage response, int index)
        {
            Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
            var result = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(frames[index].DetectionId, result.GetProperty("candidateId").GetGuid());
            Assert.Equal(items[frames[index].DetectionId].GetProperty("sourceId").GetGuid(), result.GetProperty("sourceId").GetGuid());
            Assert.Equal($"\"{result.GetProperty("version").GetString()}\"", response.Headers.ETag!.Tag);
            return result;
        }

        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Post(0, confirm, version: "stale")).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Post(0, confirm, version: items[frames[1].DetectionId].GetProperty("version").GetString())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(1, new { decision = "LINK", targetDefectId = seed.Defect, reason = "Unverified target" })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(1, new { decision = "LINK", targetDefectId = Guid.NewGuid(), reason = "Invalid target" })).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(5, confirm, version: "wrong-frame")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Post(6, confirm, version: "foreign-project")).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(0, new { decision = "CONFIRM", targetDefectId = (Guid?)null, reason = "Missing classification" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(0, new { decision = "DISMISS", targetDefectId = (Guid?)null, reason = "untrusted", approveTraining = true })).StatusCode);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Post(3, new
        {
            decision = "CONFIRM",
            targetDefectId = (Guid?)null,
            reason = "Healthy patch",
            classification = new { defectTypeCode = "REPAIR_PATCH", severity = "LOW" }
        })).StatusCode);
        var key = Guid.NewGuid();
        var confirmed = await Success(await Post(0, confirm, key), 0);
        var defect = confirmed.GetProperty("defectId").GetGuid();
        Assert.Equal("HIGH", confirmed.GetProperty("severity").GetString());
        Assert.Equal(confirmed.GetRawText(), (await Success(await Post(0, confirm, key), 0)).GetRawText());
        var conflict = await Post(0, dismiss, key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        Assert.Equal("idempotency_conflict", (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Post(0, dismiss)).StatusCode);
        var linked = await Success(await Post(1, new { decision = "LINK", targetDefectId = defect, reason = "Same location" }), 1);
        Assert.Equal(defect, linked.GetProperty("defectId").GetGuid());
        Assert.Equal("HIGH", linked.GetProperty("severity").GetString());
        // Keep the approved AI history visible, but never attach another frame after W31.
        await new RoadGuardSystem.ApiTests.Inspections.CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        if (!await db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync())
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        var closedPackage = Guid.NewGuid();
        var normalTask = Guid.NewGuid();
        var closedAt = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTasks (Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope)
            VALUES ({normalTask},{seed.Project},{routeId},'NORMAL','DRAFT',{closedAt.AddDays(1)},{closedAt},{seed.Pm},N'[]',N'[]');
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,TaskId,State,CreatedAt,ClosedAt,ClosedBy)
            VALUES ({closedPackage},{seed.Project},{routeId},{normalTask},'CLOSED',{closedAt},{closedAt},{seed.Supervisor});
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId,ReleasedAt) VALUES ({seed.Project},{defect},{closedPackage},{closedAt})
            """);
        using var refused = await Post(2, new { decision = "LINK", targetDefectId = defect, reason = "New frame" });
        Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);
        Assert.Equal("repaired_defect_requires_recurrence_review",
            (await refused.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        foreach (var i in new[] { 2, 3 })
        {
            var rejected = await Success(await Post(i, dismiss), i);
            Assert.Equal(JsonValueKind.Null, rejected.GetProperty("defectId").ValueKind);
            Assert.Equal(JsonValueKind.Null, rejected.GetProperty("severity").ValueKind);
        }
        var race = await Task.WhenAll(Post(4, dismiss), Post(4, dismiss));
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(race, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        // A real drone detection may have camera telemetry but no measured ground point.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.AiMissionFrames SET Latitude=NULL, Longitude=NULL, AccuracyMeters=NULL
            WHERE CandidateId={frames[4].DetectionId}
            """);
        var unlocated = Assert.Single((await Read($"{operations}?search={frames[4].DetectionId}"))
            .GetProperty("items").EnumerateArray());
        Assert.False(unlocated.TryGetProperty("point", out var measured) && measured.ValueKind != JsonValueKind.Null);
        Assert.Empty((await Read(query)).GetProperty("items").EnumerateArray());
        Assert.Equal(1, await db.Defects.CountAsync(d => d.ProjectId == seed.Project && d.Status == DefectStatus.Verified));
        Assert.Equal(2, await db.Set<HuyDefectSourceLink>().CountAsync(x => x.DefectId == defect && x.EndedAt == null));
        Assert.False(await db.Set<HuyTrainingLabelHead>().AnyAsync(x => x.ProjectId == seed.Project));
        Assert.Single(await db.AuditLogs.Where(a => a.EntityId == defect && a.EventType == "defect_verified").ToListAsync());
        var accepted = await CandidateDecisionRepository.AcceptedMissionFramesAsync(db, seed.Project, seed.Route, default);
        Assert.Equal(2, accepted.Length);
        Assert.All(accepted, x => Assert.Equal(defect, x.DefectId));
        var original = Assert.Single(accepted, x => x.IsOrigin);
        Assert.Equal(frames[0].DetectionId, original.CandidateId);
        var binding = await CandidateDecisionRepository.FindMissionFrameAsync(db, seed.Project, original.SourceId, original.FrameFileId, default);
        Assert.NotNull(binding);
        var log = await db.DefectVerificationLogs.SingleAsync(l => l.DefectId == defect);
        Assert.Equal(binding.EvidenceId, JsonSerializer.Deserialize<JsonElement>(log.AfterSnapshot!).GetProperty("evidenceIds")[0].GetGuid());
        Assert.Null(await CandidateDecisionRepository.FindMissionFrameAsync(db, seed.Project, original.SourceId, frames[1].FrameFileId, default));
        Assert.Empty(await CandidateDecisionRepository.AcceptedMissionFramesAsync(db, seed.Project, Guid.NewGuid(), default));
        var inventory = await Read($"/api/v1/projects/{seed.Project}/defects/worklist?routeId={routeId}");
        var row = Assert.Single(inventory.GetProperty("items").EnumerateArray());
        Assert.Equal(defect, row.GetProperty("defectId").GetGuid());
        Assert.Equal(2, row.GetProperty("sourceIds").GetArrayLength());
        Assert.Equal(2, row.GetProperty("evidenceRefs").GetArrayLength());
        var map = await Read(density);
        Assert.Equal(1, map.GetProperty("distinctCount").GetInt32());
        Assert.Equal(1, Assert.Single(map.GetProperty("points").EnumerateArray()).GetProperty("weight").GetInt32());
        await db.ProjectMembers.Where(m => m.ProjectId == seed.Project && m.UserId == seed.Pm)
            .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(0, confirm, key)).StatusCode);
    }

    private sealed class ProofReader(Dictionary<Guid, AiCandidateFactsV1> proofs) : IAiCandidateFactsReader
    {
        public Task<AnhHuyProducerResult<AiCandidateFactsV1>> ResolveAsync(Guid actorId, UserRoleCode role,
            Guid projectId, Guid detectionId, string? expectedSourceVersion = null, string? expectedGeometryVersion = null,
            string? expectedDispositionVersion = null, CancellationToken cancellationToken = default)
            => Task.FromResult(proofs.TryGetValue(detectionId, out var proof) && proof.ProjectId == projectId
                ? new AnhHuyProducerResult<AiCandidateFactsV1>(AnhHuyProducerStatus.Ready, proof)
                : new AnhHuyProducerResult<AiCandidateFactsV1>(AnhHuyProducerStatus.NotFound));
    }

    private static async Task<(Guid ClipId, Guid LegId)> SeedClipPin(RoadGuardDbContext db,
        GenuineProtectedSource.Source seed, Guid routeId, Guid mission, Guid sourceVideo)
    {
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B6.schema.sql")));
        var legId = Guid.NewGuid();
        var clipId = Guid.NewGuid();
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "QA");
        db.Add(drone);
        await db.SaveChangesAsync();
        var snapshot = JsonSerializer.Serialize(new
        {
            route = new { geometryVersion = "geometry", sections = new[] { new { roadSectionVersionId = seed.Route } } },
            legs = new[] { new { legId } }
        });
        var checksum = (await db.Files.SingleAsync(file => file.Id == sourceVideo)).Checksum;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissions(Id,ProjectId,RouteId,OperatorId,DroneId,State,Snapshot)
            VALUES({mission},{seed.Project},{routeId},{seed.Pm},{drone.Id},N'ACCEPTED',{snapshot});
            INSERT dbo.DroneMissionClips(Id,MissionId,LegId,VideoFileId,Generation,IsCurrent,State,VideoSha256,CreatedAt)
            VALUES({clipId},{mission},{legId},{sourceVideo},1,1,N'PASSED',{checksum},{DateTimeOffset.UtcNow});
            """);
        return (clipId, legId);
    }

    private async Task<Dictionary<Guid, AiCandidateFactsV1>> SeedFrames(RoadGuardDbContext db, GenuineProtectedSource.Source seed, Guid mission)
    {
        _ = sql.GetOwnedSeedDatabaseIdentity();
        await db.Database.ExecuteSqlRawAsync("""
            IF OBJECT_ID(N'dbo.AiMissionFrames', N'U') IS NULL
                CREATE TABLE dbo.AiMissionFrames(
                    ProjectId uniqueidentifier NOT NULL, MissionId uniqueidentifier NOT NULL,
                    CandidateId uniqueidentifier PRIMARY KEY REFERENCES dbo.AIDetections(Id), SourceId uniqueidentifier NOT NULL UNIQUE,
                    RouteVersionId uniqueidentifier NOT NULL, FrameFileId uniqueidentifier NOT NULL REFERENCES dbo.Files(Id),
                    EvidenceId uniqueidentifier NOT NULL UNIQUE,
                    FrameFileVersion nvarchar(128) NOT NULL, Latitude decimal(10,7) NULL, Longitude decimal(10,7) NULL,
                    AccuracyMeters decimal(10,3) NULL, RowVersion rowversion NOT NULL);
            """);
        await RoadGuardSystem.TestFixtures.FixedDefectCatalogFixture.SeedAsync(db);
        var now = DateTimeOffset.UtcNow;
        var survey = Survey.Create(Guid.NewGuid(), null, seed.Project, seed.Route,
            SurveyType.Periodic, SurveyStatus.InProgress, false, null, null);
        var data = SurveyDataVersion.Create(Guid.NewGuid(), survey.Id, 1, SurveyDataVersionStatus.Draft,
            SurveyDataIntegrityStatus.Pending, null, null, "[]");
        var block = ProcessingBlock.Create(Guid.NewGuid(), data.Id, 1, "{}");
        var model = AIModelVersion.Create(Guid.NewGuid(), "candidate fixture", Guid.NewGuid().ToString("N"),
            "fixture://local", null, null, AIModelVersionStatus.Draft, null, null);
        var hash = new string('a', 64);
        var job = ProcessingJob.CreateQueued(Guid.NewGuid(), block.Id, model.Id, seed.Project, hash, "{}", "MOCK");
        job.Complete(now);
        var attempt = ProcessingAttempt.Create(Guid.NewGuid(), job.Id, 1, now.AddMinutes(-1), now, ProcessingAttemptErrorType.None, null);
        var video = StoredFile.Create(Guid.NewGuid(), "private/" + Guid.NewGuid(), "source.mp4", "video/mp4", 100, hash, seed.Pm, now, null);
        var run = new AiMockRun
        {
            Id = Guid.NewGuid(),
            ProjectId = seed.Project,
            DatasetVersionId = data.Id,
            ProcessingJobId = job.Id,
            AttemptId = attempt.Id,
            ModelVersionId = model.Id,
            RouteVersionId = seed.Route,
            SegmentSetId = seed.Set,
            CreatedBy = seed.Pm,
            CreatedAt = now,
            FixtureVersion = "fixture",
            GeometryVersion = "geometry",
            ManifestHash = hash,
            CanonicalManifest = "{}"
        };
        db.AddRange(survey, data, block, model, job, attempt, video, run);
        await db.SaveChangesAsync();
        var result = new AiResultProvenance
        {
            Id = Guid.NewGuid(),
            RunId = run.Id,
            ProcessingJobId = job.Id,
            AttemptId = attempt.Id,
            ManifestHash = hash,
            ResultHash = hash,
            CanonicalResult = "{}",
            CompletedAt = now
        };
        db.AddRange(result, new AiManifestFileReference { RunId = run.Id, FileId = video.Id, FileVersion = "v1" });
        await db.SaveChangesAsync();
        var proofs = new Dictionary<Guid, AiCandidateFactsV1>();
        for (var i = 0; i < 7; i++)
        {
            var type = i == 3 ? "REPAIR_PATCH" : "POTHOLE";
            var frame = StoredFile.Create(Guid.NewGuid(), "private/" + Guid.NewGuid(), "frame.jpg", "image/jpeg", 32, hash, seed.Pm, now, null);
            var detection = AIDetection.Create(Guid.NewGuid(), job.Id, model.Id, seed.Route, null, type, .8m, null, null, "{}");
            db.AddRange(frame, detection, new AiDetectionProvenance
            {
                DetectionId = detection.Id,
                RunId = run.Id,
                ResultId = result.Id,
                SourceVideoFileId = video.Id,
                SourceVideoFileVersion = "v1",
                FrameFileId = frame.Id,
                FrameFileVersion = "f1",
                DerivationHash = hash,
                TimestampMilliseconds = i,
                SourceDurationMilliseconds = 1000,
                BoxX = .1m,
                BoxY = .1m,
                BoxWidth = .2m,
                BoxHeight = .2m
            });
            await db.SaveChangesAsync();
            proofs.Add(detection.Id, new("v1", detection.Id, seed.Project, data.Id, model.Id, run.Id, job.Id, attempt.Id,
                result.Id, hash, hash, "fixture", "MOCK", video.Id, "v1", frame.Id, "f1", hash, 32, "image/jpeg", i, type,
                .8m, new(.1m, .1m, .2m, .2m), seed.Route, seed.Set, null, "geometry", "UNKNOWN", "proof-v1", null, null));
            var project = i == 6 ? Guid.NewGuid() : seed.Project;
            var file = i == 5 ? proofs.Values.First().FrameFileId : frame.Id;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.AiMissionFrames(ProjectId,MissionId,CandidateId,SourceId,RouteVersionId,FrameFileId,EvidenceId,FrameFileVersion,Latitude,Longitude,AccuracyMeters)
                VALUES({project},{mission},{detection.Id},{Guid.NewGuid()},{seed.Route},{file},{Guid.NewGuid()},'f1',10.1234567,105.1234567,2);
                """);
        }
        return proofs;
    }
}
