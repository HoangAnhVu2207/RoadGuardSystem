using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Processing;
using RoadGuardSystem.BusinessObjects.Processing.Worker;
using RoadGuardSystem.Repositories.Processing;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Repositories.Implementations.Processing;
using Xunit;
using static RoadGuardSystem.ApiTests.Surveys.B6DroneMissionHttpTests;

namespace RoadGuardSystem.ApiTests.Surveys;

public sealed class DroneAiSourceTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task OnlyCurrentPassedClipEntersRealQueueAndKeepsBothSections()
    {
        await using var db = sql.CreateDbContext();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var seed = await new B6DroneMissionHttpTests(sql).OfferNineKm(db, factory);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-PM13-AI.sql")));
        using var mobile = await Bearer(factory, seed.Operator.Email!);
        await Accept(mobile, seed.Detail, seed.Drone);
        using var detail = await mobile.GetAsync(seed.Detail);
        var video = await SeedVideo(db, seed.Project, seed.Mission, seed.Operator.Id, "a");
        using var response = await Post(mobile, $"{seed.Detail}/legs/{seed.Leg}/clips",
            new { videoFileId = video, geometryVersion = "g1" }, Guid.NewGuid(), detail.Headers.ETag!.Tag);
        response.EnsureSuccessStatusCode();
        var gps = new DroneClipSource(db);
        var pending = Assert.IsType<DroneClipWork>(await gps.ClaimAsync(DateTimeOffset.UtcNow, TimeSpan.FromMinutes(1), default));
        var real = new AiVideoWorkRepository(db);
        Assert.Null(await real.NextSourceAsync("config", default));
        Assert.True(await gps.CompleteAsync(pending, new("PASSED", null, [new(0, 3000)]), DateTimeOffset.UtcNow, default));
        var source = await real.NextSourceAsync("config", default);
        Assert.NotNull(source);
        Assert.Equal(video, source.FileId);
        Assert.Equal(seed.Project, source.ProjectId);
        Assert.Equal(seed.Operator.Id, source.OwnerId);
        using var scope = JsonDocument.Parse(source.ScopeManifest!);
        Assert.Equal(2, scope.RootElement.GetArrayLength());
        Assert.Equal(source.DatasetId, (await real.NextSourceAsync("config", default))?.DatasetId);
        var section = scope.RootElement[1];
        var command = new RoadGuardSystem.Repositories.Projects.GeometryWorkflowCommand(source.OwnerId, source.ProjectId, "package",
            null, null, section.GetProperty("routeVersionId").GetGuid(), section.GetProperty("segmentSetId").GetGuid(),
            source, null, null, UserRoleCode.DroneOperator);
        var geometry = new RoadGuardSystem.Repositories.Projects.GeometryWorkflowPersistenceService(db, new(db));
        async Task<int> ReadGeometryAsync(RoadGuardSystem.Repositories.Projects.GeometryWorkflowCommand request) =>
            (await geometry.ExecuteAsync(request, (_, _) => throw new InvalidOperationException(),
                (_, _, _, _) => throw new InvalidOperationException(), default)).Status;
        Assert.Equal(403, await ReadGeometryAsync(command with { Input = null }));
        Assert.Equal(403, await ReadGeometryAsync(command with { Input = source with { DatasetId = Guid.NewGuid() } }));
        Assert.Equal(200, await ReadGeometryAsync(command));
        await PublishAsync(db, source, scope.RootElement[1], pending);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET IsCurrent=0 WHERE Id={pending.ClipId}");
        Assert.Null(await real.NextSourceAsync("config", default));
        var completed = await db.AiVideoWorkItems.AsNoTracking().SingleAsync();
        var historical = await real.ReadSourceAsync(completed, default);
        Assert.Equal(pending.ClipId, historical.Drone?.ClipId);
        Assert.Equal(403, await ReadGeometryAsync(command));
    }

    private static async Task PublishAsync(RoadGuardSystem.Repositories.RoadGuardDbContext db, AiVideoSource source,
        JsonElement section, DroneClipWork clip)
    {
        var repo = new AiVideoWorkRepository(db);
        await RoadGuardSystem.TestFixtures.FixedDefectCatalogFixture.SeedAsync(db);
        var model = AIModelVersion.Create(Guid.NewGuid(), "FT95", Guid.NewGuid().ToString("N"), "fixture/model",
            null, null, AIModelVersionStatus.Released, null, null);
        db.Add(model);
        await db.SaveChangesAsync();
        string[] labels = ["alligator crack", "longitudinal crack", "oblique crack", "pothole", "repair", "transverse crack"];
        var map = labels.ToDictionary(x => x, x => x == "repair" ? "REPAIR_PATCH" : x.Replace(' ', '_').ToUpperInvariant());
        var jobId = Guid.NewGuid();
        var attemptId = Guid.NewGuid();
        var route = section.GetProperty("routeVersionId").GetGuid();
        var segment = section.GetProperty("segmentIds")[0].GetGuid();
        var manifest = JsonSerializer.Serialize(new
        {
            sourceVideoVersion = source.SourceVideoVersion,
            drone = new { clip.MissionId, clip.ClipId, clip.LegId, clip.Generation }
        });
        var manifestHash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(manifest))).ToLowerInvariant();
        var proof = new AiVideoGpsProof(new string('d', 64), 100, 0, 1000);
        var admission = JsonSerializer.Serialize(new
        {
            projectId = source.ProjectId,
            datasetId = source.DatasetId,
            sourceVideoFileId = source.FileId,
            jobId,
            attemptId,
            modelVersionId = model.Id,
            inputSha256 = source.Sha256,
            inputBytes = source.Bytes,
            manifestHash,
            inputDurationMs = 1000,
            telemetryInput = new { outcome = "EXTRACTED_VALID", sha256 = proof.SrtSha256, bytes = proof.SrtBytes }
        });
        var id = await repo.PrepareAsync(source, new(jobId, attemptId, model.Id, "config", admission, manifest, manifestHash, proof), map, default);
        var now = DateTimeOffset.UtcNow.AddSeconds(1);
        foreach (var state in new[] { AiVideoWorkState.Admitted, AiVideoWorkState.ArtifactsReady })
        {
            Assert.NotNull(await repo.ClaimAsync("worker", now, TimeSpan.FromMinutes(1), default));
            await repo.ChangeAsync(id, "worker", attemptId, state, null, now, now, default);
        }
        Assert.NotNull(await repo.ClaimAsync("worker", now, TimeSpan.FromMinutes(1), default));
        var raw = new AiRegisteredArtifact(Guid.NewGuid(), new string('b', 64), 40, "application/json", "RAW_RESULT", "fixture/result.json", null, null);
        var frame = new AiRegisteredArtifact(Guid.NewGuid(), new string('c', 64), 20, "image/jpeg", "FRAME", "fixture/frame.jpg", 100, 100);
        var payload = JsonSerializer.Serialize(new { timestampMs = 500, droneSectionVersionId = route, droneSegmentId = segment });
        var detection = new AiProposedDetection(Guid.NewGuid(), frame.ArtifactId, "pothole", "POTHOLE", .9m, payload);
        await repo.CompleteAsync(id, "worker", attemptId, [raw, frame], [detection], map, now, default);
        var matches = await db.Database.SqlQuery<Guid>($"""
            SELECT f.CandidateId AS [Value] FROM dbo.AiMissionFrames f
            JOIN dbo.AiWorkerArtifacts a ON a.FileId=f.FrameFileId AND a.AttemptId={attemptId}
            WHERE f.ProjectId={source.ProjectId} AND f.MissionId={clip.MissionId} AND f.FrameFileVersion={frame.Sha256}
            AND f.RouteVersionId={route} AND f.Latitude IS NULL AND f.Longitude IS NULL AND f.AccuracyMeters IS NULL
            """).ToArrayAsync();
        Assert.Equal(detection.Id, Assert.Single(matches));
    }
}
