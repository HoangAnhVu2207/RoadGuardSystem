using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Files;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;
using static RoadGuardSystem.ApiTests.Infrastructure.CrewTaskRouteTestData;

namespace RoadGuardSystem.ApiTests.Surveys;

public sealed class B6DroneWorkerTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    private static readonly CancellationToken Ct = CancellationToken.None;
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 0, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan LeaseTime = TimeSpan.FromMinutes(1);
    private static readonly string Checksum = new('a', 64);

    // Local acceptance dataset only. The repository contains no footage or recorded coordinates.
    [DroneMedia]
    public async Task EmbeddedTrackIsRequiredAndRenamedQuickTimeIsNotAnMp4()
    {
        var root = Environment.GetEnvironmentVariable("ROADGUARD_B6_MEDIA")!;
        using var route = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(root, "route.geojson"), Ct));
        var points = route.RootElement.GetProperty("geometry").GetProperty("coordinates");
        var start = points[0];
        var end = points[points.GetArrayLength() - 1];
        await using var db = sql.CreateDbContext();
        foreach (var (name, state, reason) in new[]
        {
            ("gps.mp4", "PASSED", (string?)null),
            ("no-gps.mp4", "SUPPLEMENT_REQUIRED", "NO_SUBTITLE_STREAM"),
            ("renamed.mp4", "SUPPLEMENT_REQUIRED", "VIDEO_METADATA_INVALID")
        })
        {
            var path = Path.Combine(root, name);
            await using var bytes = File.OpenRead(path);
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(bytes, Ct)).ToLowerInvariant();
            var (mission, leg, clip, _) = await SeedAsync(db, bytes.Length, sha);
            var snapshot = JsonSerializer.Serialize(new
            {
                projectionSrid = 32648,
                measurePoints = new[] { new { measureM = 0, longitude = start[0], latitude = start[1] },
                    new { measureM = 100, longitude = end[0], latitude = end[1] } },
                projectionLimits = new { maxCrossTrackM = 30, maxSampleDistanceM = 20, maxMeasureStepM = 20, branchAmbiguityM = 1 },
                legs = new[] { new { legId = leg, fromM = 0, toM = 100 } }
            });
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissions SET Snapshot={snapshot} WHERE Id={mission}", Ct);
            var spool = Directory.CreateTempSubdirectory("roadguard-b6-media-");
            try
            {
                var worker = new DroneClipGpsCoordinator(new(db), new LocalVideo(path), new() { TempRoot = spool.FullName }, TimeProvider.System);
                Assert.True(await worker.TickAsync(Ct));
                var result = await db.Database.SqlQuery<MediaResult>($"""
                    SELECT State,Reason,Flown FROM dbo.DroneMissionClips WHERE Id={clip}
                    """).SingleAsync(Ct);
                Assert.Equal(state, result.State);
                Assert.Equal(reason, result.Reason);
                Assert.Equal(state == "PASSED", result.Flown is not null);
            }
            finally
            {
                spool.Delete(recursive: true);
            }
        }
    }

    private sealed record MediaResult(string State, string? Reason, string? Flown);

    private sealed class DroneMediaAttribute : FactAttribute
    {
        public DroneMediaAttribute()
        {
            if (string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("ROADGUARD_B6_MEDIA")))
                Skip = "Set ROADGUARD_B6_MEDIA to an isolated 100 m fixture with route.geojson, gps.mp4, no-gps.mp4 and renamed.mp4 (MOV). Requires ffmpeg and ffprobe.";
        }
    }

    public sealed class PreviewMedia
    {
        [DroneMedia]
        public async Task VerifiedMissionMp4ProducesPlayablePreviewWithoutAi()
        {
            var path = Path.Combine(Environment.GetEnvironmentVariable("ROADGUARD_B6_MEDIA")!, "gps.mp4");
            await using var bytes = File.OpenRead(path);
            var sha = Convert.ToHexString(await SHA256.HashDataAsync(bytes, Ct)).ToLowerInvariant();
            var source = new PreviewSource(Guid.NewGuid(), sha, bytes.Length, "mission.mp4", true);
            var spool = Directory.CreateTempSubdirectory("roadguard-b61-preview-");
            try
            {
                var store = new VideoPreviewStore(spool.FullName);
                using var lease = store.TryStart(source.Id, sha);
                Assert.NotNull(lease);
                await SurveyPreviewEncoder.EncodeAsync(source, new LocalVideo(path), lease, Ct);
                var result = store.Read(source.Id, sha);
                Assert.Equal("READY", result.Status);
                Assert.True(result.SizeBytes > 0 && result.SizeBytes < bytes.Length);
            }
            finally { spool.Delete(true); }
        }
    }

    private sealed class LocalVideo(string path) : IUploadObjectStorage
    {
        public Task<Stream> OpenReadAsync(string objectKey, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream>(File.OpenRead(path));
        public Task<string> InitiateAsync(string objectKey, string mediaType, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string objectKey, string uploadId,
            IReadOnlyList<int> partNumbers, DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string objectKey, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken cancellationToken = default)
            => throw new NotSupportedException();
    }

    [Fact]
    public async Task BusySpoolDoesNotClaimAClipOrConsumeAnAttempt()
    {
        await using var db = sql.CreateDbContext();
        var (_, _, clip, _) = await SeedAsync(db);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var storage = factory.Services.GetRequiredService<IUploadObjectStorage>();
        var spool = Directory.CreateTempSubdirectory("roadguard-b6-gps-");
        var lockPath = Path.Combine(spool.FullName, "drone-gps.lock");
        try
        {
            await using (var occupied = new FileStream(lockPath, FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None))
            {
                var worker = new DroneClipGpsCoordinator(new(db), storage, new() { TempRoot = spool.FullName }, TimeProvider.System);
                Assert.False(await worker.TickAsync(Ct));
            }

            var work = Assert.IsType<DroneClipWork>(await new DroneClipSource(db).ClaimAsync(DateTimeOffset.UtcNow, LeaseTime, Ct));
            Assert.Equal(clip, work.ClipId);
            Assert.Equal(1, work.Attempts);
        }
        finally
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET IsCurrent=0 WHERE Id={clip}", Ct);
            File.Delete(lockPath);
            spool.Delete();
        }
    }

    [Fact]
    public async Task SupersededWorkerCannotPublishBeforeOrAfterReplacement()
    {
        await using var db = sql.CreateDbContext();
        var (mission, leg, first, file) = await SeedAsync(db);
        var worker = new DroneClipSource(db);
        var old = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(Now, LeaseTime, Ct));
        Assert.Equal(first, old.ClipId);
        Assert.Equal(file, old.VideoFileId);

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneMissionClips SET IsCurrent=0 WHERE Id={first}
            """, Ct);
        var before = await MissionVersionAsync(db, mission);
        Assert.Null(await worker.SourceAsync(old, Now.AddSeconds(1), Ct));
        Assert.False(await worker.CompleteAsync(old, new("PASSED", null, [new(0, 100)]), Now.AddSeconds(1), Ct));
        Assert.Equal(before, await MissionVersionAsync(db, mission));

        var replacement = await InsertClipAsync(db, mission, leg, file, 2);
        Assert.False(await worker.CompleteAsync(old, new("PASSED", null, [new(0, 100)]), Now.AddSeconds(2), Ct));
        var current = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(Now.AddSeconds(2), LeaseTime, Ct));
        Assert.Equal(replacement, current.ClipId);
        Assert.NotNull(await worker.SourceAsync(current, Now.AddSeconds(2), Ct));
        Assert.True(await worker.CompleteAsync(current, new("PASSED", null, [new(0, 80)]), Now.AddSeconds(3), Ct));
        Assert.False(await worker.CompleteAsync(current, new("PASSED", null, [new(0, 90)]), Now.AddSeconds(4), Ct));
        Assert.NotEqual(before, await MissionVersionAsync(db, mission));
        var flown = await db.Database.SqlQuery<string>($"""
            SELECT Flown AS [Value] FROM dbo.DroneMissionClips WHERE Id={replacement}
            """).SingleAsync(Ct);
        Assert.Equal("""[{"fromM":0,"toM":80}]""", flown);
    }

    [Fact]
    public async Task ExpiredLeaseCanBeReclaimedAndOnlyLatestLeaseCompletes()
    {
        await using var db = sql.CreateDbContext();
        var (_, _, first, _) = await SeedAsync(db);
        var worker = new DroneClipSource(db);
        var expired = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(Now, LeaseTime, Ct));
        Assert.Equal(first, expired.ClipId);
        Assert.Null(await worker.ClaimAsync(Now.AddSeconds(1), LeaseTime, Ct));

        var replacement = Assert.IsType<DroneClipWork>(await worker.ClaimAsync(Now + LeaseTime, LeaseTime, Ct));
        Assert.Equal(first, replacement.ClipId);
        Assert.NotEqual(expired.LeaseId, replacement.LeaseId);
        Assert.False(await worker.CompleteAsync(expired, new("GPS_GAP", "GPS_COVERAGE_GAP", []), Now + LeaseTime, Ct));
        Assert.True(await worker.CompleteAsync(replacement, new("GPS_GAP", "GPS_COVERAGE_GAP", []), Now + LeaseTime, Ct));
    }

    private async Task<(Guid Mission, Guid Leg, Guid Clip, Guid File)> SeedAsync(RoadGuardDbContext db, long bytes = 40, string? hash = null)
    {
        hash ??= Checksum;
        await InstallSchema(db);
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(SchemaPath("RC4-BE-B6.schema.sql"), Ct), Ct);
        var user = await sql.CreateUserAsync($"b6worker-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "B6 worker", null, null, null, null, Now);
        var device = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "B6");
        var file = Guid.NewGuid();
        var objectKey = $"uploads/{file:N}";
        db.AddRange(project, device, StoredFile.Create(file, objectKey, "b6.mp4", "video/mp4", bytes, hash, user.Id, Now, null));
        db.Add(new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            UserId = user.Id,
            RoleCode = user.RoleCode,
            Status = ProjectMemberStatus.Active,
            ValidFrom = new(2020, 1, 1)
        });
        await db.SaveChangesAsync(Ct);
        var upload = UploadSession.Create(Guid.NewGuid(), file, user.Id, objectKey, "SURVEY_VIDEO", "video/mp4", bytes, hash, 8 * 1024 * 1024, Now.AddDays(1));
        upload.StartUploading("b6-worker-upload", Now);
        db.Add(upload);
        await db.SaveChangesAsync(Ct);
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), Now);
        upload.MarkVerified();
        await db.SaveChangesAsync(Ct);
        var route = Guid.NewGuid();
        var sections = await SeedSections(db, project.Id);
        await SeedRoute(db, project.Id, route, "g1", sections);
        var mission = Guid.NewGuid();
        var leg = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissions(Id,ProjectId,RouteId,OperatorId,DroneId,State,Snapshot)
            VALUES({mission},{project.Id},{route},{user.Id},{device.Id},N'ACCEPTED',{System.Text.Json.JsonSerializer.Serialize(new { })});
            INSERT dbo.DroneMissionUploadFiles(FileId,MissionId) VALUES({file},{mission});
            """, Ct);
        return (mission, leg, await InsertClipAsync(db, mission, leg, file, 1, hash), file);
    }

    private static async Task<Guid> InsertClipAsync(RoadGuardDbContext db, Guid mission, Guid leg, Guid file, int generation, string? hash = null)
    {
        var clip = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissionClips(Id,MissionId,LegId,VideoFileId,Generation,IsCurrent,VideoSha256,CreatedAt)
            VALUES({clip},{mission},{leg},{file},{generation},1,{hash ?? Checksum},{Now});
            """, Ct);
        return clip;
    }

    private static Task<byte[]> MissionVersionAsync(RoadGuardDbContext db, Guid mission)
        => db.Database.SqlQuery<byte[]>($"""
            SELECT RowVersion AS [Value] FROM dbo.DroneMissions WHERE Id={mission}
            """).SingleAsync(Ct);
}

