using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Files;

[Collection(AuthenticationApiFixture.Name)]
public sealed class B6DroneUploadHttpTests(AuthenticationSqlServerFixture sql)
{
    private const string Uploads = "/api/v1/uploads";
    private static readonly byte[] Video = [1, 2, 3, 4, 5];
    private static readonly string Checksum = Convert.ToHexString(SHA256.HashData(Video)).ToLowerInvariant();

    [Fact]
    public async Task DroneMissionRejectsSidecarBeforeCreatingAnUpload()
    {
        var seed = await SeedAsync();
        await using var factory = Factory();
        using var mobile = await BearerAsync(factory, seed.Operator);
        using var sidecar = await PostAsync(mobile, Uploads,
            Upload(seed.Project, seed.Mission, "TELEMETRY", "application/x-subrip", "flight.srt"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, sidecar.StatusCode);
        Assert.Equal("upload_validation_failed", (await BodyAsync(sidecar)).GetProperty("code").GetString());
        await using var db = sql.CreateDbContext();
        Assert.False(await db.FileScopes.AnyAsync(scope => scope.TargetId == seed.Mission));
    }

    [Fact]
    public async Task AcceptedOperatorCanCreateAnUploadAtTheVideoLimit()
    {
        const long limit = 8589934592L;
        var seed = await SeedAsync();
        await using var factory = Factory();
        using var mobile = await BearerAsync(factory, seed.Operator);
        using var created = await PostAsync(mobile, Uploads, Upload(seed.Project, seed.Mission, sizeBytes: limit));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var fileId = (await BodyAsync(created)).GetProperty("fileId").GetGuid();
        await using var db = sql.CreateDbContext();
        Assert.Equal(seed.Mission, await db.Database.SqlQuery<Guid>($"""
            SELECT MissionId AS [Value] FROM dbo.DroneMissionUploadFiles WHERE FileId={fileId}
            """).SingleAsync());

        using var tooLarge = await PostAsync(mobile, Uploads, Upload(seed.Project, seed.Mission, sizeBytes: limit + 1));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, tooLarge.StatusCode);
        Assert.Equal(limit, (await BodyAsync(tooLarge)).GetProperty("maxBytes").GetInt64());
    }

    [Fact]
    public async Task DroneTargetRejectsOtherOperatorsWrongProjectsAndUnrelatedPurposes()
    {
        var seed = await SeedAsync();
        await using var factory = Factory();
        using var mobile = await BearerAsync(factory, seed.Operator);
        using var other = await BearerAsync(factory, seed.OtherOperator);
        using var wrongOperator = await PostAsync(other, Uploads, Upload(seed.Project, seed.Mission));
        Assert.Equal(HttpStatusCode.Forbidden, wrongOperator.StatusCode);
        using var wrongProject = await PostAsync(mobile, Uploads, Upload(seed.OtherProject, seed.Mission));
        Assert.Equal(HttpStatusCode.Forbidden, wrongProject.StatusCode);
        using var wrongPurpose = await PostAsync(mobile, Uploads, Upload(seed.Project, seed.Mission, "DOCUMENT", "application/pdf", "notes.pdf"));
        Assert.Equal(HttpStatusCode.Forbidden, wrongPurpose.StatusCode);

        await ChangeStateAsync(seed.Mission, "DECLINED");
        using var declined = await PostAsync(mobile, Uploads, Upload(seed.Project, seed.Mission));
        Assert.Equal(HttpStatusCode.Forbidden, declined.StatusCode);
        await using var db = sql.CreateDbContext();
        Assert.False(await db.FileScopes.AnyAsync(x => x.TargetId == seed.Mission));
    }

    [Fact]
    public async Task RevokedOperatorCannotRenewPartUrlsReadSessionOrReplayComplete()
    {
        var seed = await SeedAsync();
        await using var factory = Factory();
        using var mobile = await BearerAsync(factory, seed.Operator);
        var createKey = Guid.NewGuid();
        var (uploadId, _) = await CreateVideoAsync(mobile, seed, createKey);
        var partKey = Guid.NewGuid();
        using var signed = await PostAsync(mobile, $"{Uploads}/{uploadId:D}/part-urls", new { partNumbers = new[] { 1 } }, partKey);
        Assert.Equal(HttpStatusCode.OK, signed.StatusCode);
        using var before = await mobile.GetAsync($"{Uploads}/{uploadId:D}");
        Assert.Equal(HttpStatusCode.OK, before.StatusCode);
        var receiptKey = Guid.NewGuid();
        using var firstComplete = await CompleteAsync(mobile, uploadId, before.Headers.ETag!.Tag, receiptKey);
        Assert.Equal(HttpStatusCode.Accepted, firstComplete.StatusCode);

        await using (var db = sql.CreateDbContext())
        {
            var membership = await db.ProjectMembers.SingleAsync(x => x.ProjectId == seed.Project && x.UserId == seed.Operator.Id);
            membership.Status = ProjectMemberStatus.Ended;
            await db.SaveChangesAsync();
        }
        using var createReplay = await PostAsync(mobile, Uploads, Upload(seed.Project, seed.Mission), createKey);
        Assert.Equal(HttpStatusCode.Forbidden, createReplay.StatusCode);
        using var newUrls = await PostAsync(mobile, $"{Uploads}/{uploadId:D}/part-urls", new { partNumbers = new[] { 1 } }, partKey);
        Assert.Equal(HttpStatusCode.Forbidden, newUrls.StatusCode);
        using var resume = await mobile.GetAsync($"{Uploads}/{uploadId:D}");
        Assert.Equal(HttpStatusCode.Forbidden, resume.StatusCode);
        using var completeReplay = await CompleteAsync(mobile, uploadId, before.Headers.ETag!.Tag, receiptKey);
        Assert.Equal(HttpStatusCode.Forbidden, completeReplay.StatusCode);
    }

    [Fact]
    public async Task CurrentAttachedVideoCanBeStreamedByItsProjectManager()
    {
        var seed = await SeedAsync();
        var clock = new TestClock();
        await using var factory = Factory(clock);
        using var mobile = await BearerAsync(factory, seed.Operator);
        using var outsider = await BearerAsync(factory, seed.OtherOperator);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        using var otherProjectPm = await WebCookieTestClient.Login(factory, seed.OtherManager.Email!);
        var (uploadId, fileId) = await CreateVideoAsync(mobile, seed);
        var sessionPath = $"{Uploads}/{uploadId:D}";
        var mediaPath = $"/api/v1/files/{fileId:D}";
        using var denied = await outsider.GetAsync(sessionPath);
        Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);

        var partKey = Guid.NewGuid();
        using var parts = await PostAsync(mobile, $"{sessionPath}/part-urls", new { partNumbers = new[] { 1 } }, partKey);
        Assert.Equal(HttpStatusCode.OK, parts.StatusCode);
        var originalExpiry = (await BodyAsync(parts)).GetProperty("parts")[0].GetProperty("expiresAt").GetDateTimeOffset();
        clock.Advance(TimeSpan.FromMinutes(16));
        using var expired = await PostAsync(mobile, $"{sessionPath}/part-urls", new { partNumbers = new[] { 1 } }, partKey);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("upload_part_urls_expired", (await BodyAsync(expired)).GetProperty("code").GetString());
        using var renewed = await PostAsync(mobile, $"{sessionPath}/part-urls", new { partNumbers = new[] { 1 } });
        Assert.Equal(HttpStatusCode.OK, renewed.StatusCode);
        Assert.True((await BodyAsync(renewed)).GetProperty("parts")[0].GetProperty("expiresAt").GetDateTimeOffset() > originalExpiry);

        using var session = await mobile.GetAsync(sessionPath);
        Assert.Equal(HttpStatusCode.OK, session.StatusCode);
        var completeKey = Guid.NewGuid();
        using var complete = await CompleteAsync(mobile, uploadId, session.Headers.ETag!.Tag, completeKey);
        Assert.Equal(HttpStatusCode.Accepted, complete.StatusCode);
        using var replay = await CompleteAsync(mobile, uploadId, session.Headers.ETag.Tag, completeKey);
        Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
        Assert.Equal(complete.Headers.ETag!.Tag, replay.Headers.ETag!.Tag);

        using (var scope = factory.Services.CreateScope())
            Assert.Equal(UploadPersistenceStatus.Success,
                await scope.ServiceProvider.GetRequiredService<IUploadRepository>().VerifyAsync(uploadId));
        using var verifiedSession = await mobile.GetAsync(sessionPath);
        Assert.Equal("VERIFIED", (await BodyAsync(verifiedSession)).GetProperty("status").GetString());
        using var verified = await mobile.GetAsync(mediaPath);
        Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
        var metadata = await BodyAsync(verified);
        Assert.Equal("VERIFIED", metadata.GetProperty("status").GetString());
        Assert.Equal(Checksum, metadata.GetProperty("checksumSha256").GetString());
        Assert.Equal(Video.Length, metadata.GetProperty("sizeBytes").GetInt64());

        using var unattached = await pm.GetAsync($"{mediaPath}/content");
        Assert.Equal(HttpStatusCode.Forbidden, unattached.StatusCode);
        await AttachVideoAsync(seed, fileId);
        using var wrongProject = await otherProjectPm.GetAsync($"{mediaPath}/content");
        Assert.Equal(HttpStatusCode.Forbidden, wrongProject.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{mediaPath}/content");
        request.Headers.Range = new RangeHeaderValue(1, 3);
        using var range = await pm.SendAsync(request);
        Assert.Equal(HttpStatusCode.PartialContent, range.StatusCode);
        Assert.Equal("bytes 1-3/5", range.Content.Headers.ContentRange?.ToString());
        Assert.Equal(new byte[] { 2, 3, 4 }, await range.Content.ReadAsByteArrayAsync());

        await using (var db = sql.CreateDbContext())
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET IsCurrent=0 WHERE VideoFileId={fileId}");
        using var replaced = await pm.GetAsync($"{mediaPath}/content");
        Assert.Equal(HttpStatusCode.Forbidden, replaced.StatusCode);
    }

    private async Task<Seed> SeedAsync()
    {
        var op = await UserAsync(UserRoleCode.DroneOperator);
        var other = await UserAsync(UserRoleCode.DroneOperator);
        var manager = await UserAsync(UserRoleCode.ProjectManager);
        var otherManager = await UserAsync(UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "B6 Upload", null, null, null, null, DateTimeOffset.UtcNow);
        var otherProject = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Other B6 Upload", null, null, null, null, DateTimeOffset.UtcNow);
        var since = new DateOnly(2000, 1, 1);
        await using var db = sql.CreateDbContext();
        db.AddRange(project, otherProject, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, manager.Id, since),
            ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), otherProject.Id, otherManager.Id, since));
        foreach (var (member, projectId) in new[] { (op, project.Id), (other, project.Id), (op, otherProject.Id) })
            db.Add(new ProjectMember
            {
                Id = Guid.NewGuid(),
                ProjectId = projectId,
                UserId = member.Id,
                RoleCode = member.RoleCode,
                Status = ProjectMemberStatus.Active,
                ValidFrom = since
            });
        await db.SaveChangesAsync();
        await CrewTaskRouteTestData.InstallSchema(db);
        var route = Guid.NewGuid();
        var sections = await CrewTaskRouteTestData.SeedSections(db, project.Id);
        await CrewTaskRouteTestData.SeedRoute(db, project.Id, route, "upload-g1", sections);
        var path = CrewTaskRouteTestData.SchemaPath("RC4-BE-B6.schema.sql");
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(path));
        var mission = Guid.NewGuid();
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "B6 fixture");
        db.Add(drone);
        await db.SaveChangesAsync();
        const string snapshot = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.DroneMissions(Id,ProjectId,OperatorId,State,RouteId,DroneId,Snapshot)
            VALUES ({mission},{project.Id},{op.Id},N'ACCEPTED',{route},{drone.Id},{snapshot})
            """);
        return new Seed(project.Id, otherProject.Id, mission, op, other, manager, otherManager);
    }

    private async Task ChangeStateAsync(Guid missionId, string state)
    {
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneMissions SET State={state}, DroneId=NULL, DeclineReason=N'Test decline' WHERE Id={missionId}
            """);
    }

    private async Task AttachVideoAsync(Seed seed, Guid fileId)
    {
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.DroneMissionClips(Id,MissionId,LegId,VideoFileId,Generation,IsCurrent,VideoSha256,CreatedAt)
            VALUES ({Guid.NewGuid()},{seed.Mission},{Guid.NewGuid()},{fileId},1,1,{Checksum},{DateTimeOffset.UtcNow})
            """);
    }

    private Task<ApplicationUser> UserAsync(UserRoleCode role)
        => sql.CreateUserAsync($"b6-upload-{Guid.NewGuid():N}", "Current1!", role);

    private AuthenticationWebApplicationFactory Factory(TestClock? clock = null)
        => new(sql.ConnectionString, accessTokenLifetimeMinutes: 60, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage, VideoStorage>();
            if (clock is null) return;
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(clock);
        });

    private static async Task<HttpClient> BearerAsync(AuthenticationWebApplicationFactory factory, ApplicationUser operationUser)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = operationUser.Email, password = "Current1!" });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new("Bearer", (await BodyAsync(login)).GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<(Guid UploadId, Guid FileId)> CreateVideoAsync(HttpClient client, Seed seed, Guid? key = null)
    {
        using var created = await PostAsync(client, Uploads, Upload(seed.Project, seed.Mission), key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var payload = await BodyAsync(created);
        return (payload.GetProperty("id").GetGuid(), payload.GetProperty("fileId").GetGuid());
    }

    private static object Upload(Guid projectId, Guid targetId, string purpose = "SURVEY_VIDEO", string mediaType = "video/mp4",
        string fileName = "flight.mp4", long sizeBytes = 5) =>
        new { projectId, targetId, purpose, mediaType, fileName, sizeBytes, checksumSha256 = Checksum };

    private static Task<JsonElement> BodyAsync(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();

    private static Task<HttpResponseMessage> CompleteAsync(HttpClient client, Guid uploadId, string etag, Guid key)
        => PostAsync(client, $"{Uploads}/{uploadId:D}/complete",
            new { checksumSha256 = Checksum, parts = new[] { new { partNumber = 1, eTag = "test-part-etag" } } }, key, etag);

    private static async Task<HttpResponseMessage> PostAsync(HttpClient client, string path, object payload, Guid? key = null, string? etag = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(payload) };
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString("D"));
        if (etag is not null) request.Headers.IfMatch.ParseAdd(etag);
        return await client.SendAsync(request);
    }

    private sealed record Seed(Guid Project, Guid OtherProject, Guid Mission,
        ApplicationUser Operator, ApplicationUser OtherOperator, ApplicationUser Manager, ApplicationUser OtherManager);

    private sealed class TestClock : TimeProvider
    {
        private TimeSpan _offset;
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow + _offset;
        public void Advance(TimeSpan offset) => _offset += offset;
    }

    private sealed class VideoStorage : IUploadObjectStorage, IRangedUploadObjectStorage
    {
        public Task<string> InitiateAsync(string objectKey, string mediaType, CancellationToken cancellationToken = default)
            => Task.FromResult($"test-{objectKey}");

        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string objectKey, string uploadId, IReadOnlyList<int> partNumbers,
            DateTimeOffset expiresAt, CancellationToken cancellationToken = default)
            => Task.FromResult<IReadOnlyList<PresignedUploadPart>>(partNumbers.Select(part =>
                new PresignedUploadPart(part, $"https://storage.test/{uploadId}/{part}", expiresAt)).ToArray());

        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string objectKey, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken cancellationToken = default)
            => Task.FromResult(new UploadObjectVerification(Video.Length, Checksum, "video/mp4"));

        public Task<Stream> OpenReadAsync(string objectKey, CancellationToken cancellationToken = default)
            => Task.FromResult<Stream>(new MemoryStream(Video, writable: false));

        public Task<Stream> OpenRangeAsync(string objectKey, long first, long last, CancellationToken token = default)
            => Task.FromResult<Stream>(new MemoryStream(Video[(int)first..((int)last + 1)], writable: false));
    }
}
