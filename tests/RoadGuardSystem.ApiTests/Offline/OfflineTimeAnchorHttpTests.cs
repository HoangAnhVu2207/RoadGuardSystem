using Microsoft.OpenApi;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Idempotency;
using RoadGuardSystem.BusinessObjects.Offline;
using Xunit;

namespace RoadGuardSystem.ApiTests.Offline;

public sealed class OfflineTimeAnchorHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task ServerAnchorsAreOwnedIdempotentReadOnlyOnGetAndRevokedWithDevice()
    {
        await using var db = sql.CreateDbContext(); var source = await GenuineProtectedSource.Seed(db, sql);
        var time = new Clock(DateTimeOffset.UtcNow.AddMinutes(-2));
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: s => s.AddSingleton<TimeProvider>(time));
        var swagger = factory.Services.GetRequiredService<Swashbuckle.AspNetCore.Swagger.ISwaggerProvider>().GetSwagger("v1");
        if (Environment.GetEnvironmentVariable("RG_NORMAL_TIME_SWAGGER") is { } output)
        {
            using var document = new StringWriter(); var writer = new Microsoft.OpenApi.Writers.OpenApiJsonWriter(document);
            swagger.SerializeAsV3(writer); await File.WriteAllTextAsync(output, document.ToString());
        }
        var anchorPath = swagger.Paths["/api/v1/projects/{projectId}/offline/time-anchors"].Operations[Microsoft.OpenApi.Models.OperationType.Post];
        Assert.Contains(anchorPath.Parameters, p => p.Name == "Idempotency-Key" && p.Required);
        Assert.Contains(anchorPath.Security, requirement => requirement.Keys.Any(k => k.Reference.Id == "Bearer"));
        Assert.Contains(anchorPath.Security, requirement => requirement.Keys.Any(k => k.Reference.Id == "WebSession") && requirement.Keys.Any(k => k.Reference.Id == "CsrfToken"));
        Assert.True(swagger.Components.Schemas["RepairExecutionEventTimeFact"].Properties["timeAssessment"].Nullable);
        using var crew = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Crew)).Email!);
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Pm)).Email!);
        using var sup = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Supervisor)).Email!);
        var root = $"/api/v1/projects/{source.Project}/offline";
        using var keys = OfflineDeviceKeys.Generate(source.Crew, Guid.NewGuid().ToString("D"));
        using var registered = await Post(crew, root + "/devices", new { deviceId = Guid.Parse(keys.PublicKeys.DeviceId), keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey });
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var device = (await registered.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var body = new OfflineTimeAnchorInput(device, 10000, "MILLISECONDS", "ANDROID_BOOT_COUNT", "7");
        var key = Guid.NewGuid().ToString();
        var rejectedBody = body with { RequestSentMonotonicMilliseconds = -1 };
        var auditCount = await db.AuditLogs.CountAsync(x => x.EventType == "offline_time_anchor_issued" && x.EntityId == device);
        using var rejected = await Post(crew, root + "/time-anchors", rejectedBody, key);
        Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
        Assert.Equal("validation_error", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.ProjectId == source.Project && x.IdempotencyKey == key));
        Assert.Equal(auditCount, await db.AuditLogs.CountAsync(x => x.EventType == "offline_time_anchor_issued" && x.EntityId == device));
        using var issued = await Post(crew, root + "/time-anchors", body, key);
        Assert.True(issued.StatusCode == HttpStatusCode.Created, await issued.Content.ReadAsStringAsync());
        var anchor = (await issued.Content.ReadFromJsonAsync<OfflineTimeAnchor>())!;
        if (Environment.GetEnvironmentVariable("RG_ANCHOR_SOURCE_EVIDENCE") is { } evidence)
            await File.WriteAllTextAsync(evidence, await issued.Content.ReadAsStringAsync());
        Assert.Equal(time.GetUtcNow(), anchor.ServerIssuedAt); Assert.Equal(source.Crew, anchor.ActorId); Assert.Null(anchor.ExpiresAt);
        using var replay = await Post(crew, root + "/time-anchors", body, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode); Assert.Equal(anchor, await replay.Content.ReadFromJsonAsync<OfflineTimeAnchor>());
        foreach (long? milliseconds in new long?[] { 0, null })
        {
            var boundaryBody = body with { RequestSentMonotonicMilliseconds = milliseconds };
            var boundaryKey = Guid.NewGuid().ToString();
            using var boundaryIssued = await Post(crew, root + "/time-anchors", boundaryBody, boundaryKey);
            Assert.Equal(HttpStatusCode.Created, boundaryIssued.StatusCode);
            var boundaryAnchor = await boundaryIssued.Content.ReadFromJsonAsync<OfflineTimeAnchor>();
            Assert.NotNull(boundaryAnchor);
            Assert.Equal(milliseconds, boundaryAnchor.RequestSentMonotonicMilliseconds);
            using var boundaryReplay = await Post(crew, root + "/time-anchors", boundaryBody, boundaryKey);
            Assert.Equal(HttpStatusCode.OK, boundaryReplay.StatusCode);
            Assert.Equal(boundaryAnchor, await boundaryReplay.Content.ReadFromJsonAsync<OfflineTimeAnchor>());
        }

        const string operation = "h5.offline.time-anchor-create.v1";
        var legacyKey = Guid.NewGuid().ToString();
        var legacyAnchor = anchor with { Id = Guid.NewGuid(), RequestSentMonotonicMilliseconds = -1, Version = "" };
        var json = new JsonSerializerOptions(JsonSerializerDefaults.Web);
        legacyAnchor = legacyAnchor with { Version = Digest(JsonSerializer.Serialize(legacyAnchor, json)) };
        var legacyFingerprint = Digest(JsonSerializer.Serialize(new
        {
            ProjectId = source.Project,
            Action = "time-anchor-create",
            Input = rejectedBody
        }, json));
        var legacyReceipt = IdempotencyRecord.Create(source.Crew, source.Project, operation, legacyKey,
            legacyFingerprint, legacyAnchor.Id, JsonSerializer.Serialize(legacyAnchor, json), time.GetUtcNow());
        db.IdempotencyRecords.Add(legacyReceipt);
        await db.SaveChangesAsync();
        using var legacyReplay = await Post(crew, root + "/time-anchors", rejectedBody, legacyKey);
        Assert.Equal(HttpStatusCode.BadRequest, legacyReplay.StatusCode);
        Assert.Equal("validation_error", (await legacyReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(legacyAnchor, await crew.GetFromJsonAsync<OfflineTimeAnchor>(root + $"/time-anchors/{legacyAnchor.Id}"));
        Assert.Equal(legacyReceipt.OutcomeJson,
            await db.IdempotencyRecords.Where(x => x.Id == legacyReceipt.Id).Select(x => x.OutcomeJson).SingleAsync());

        using var keyConflict = await Post(crew, root + "/time-anchors", body with { RequestSentMonotonicMilliseconds = 10001 }, key);
        Assert.Equal(HttpStatusCode.Conflict, keyConflict.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(pm, root + "/time-anchors", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(sup, root + "/time-anchors", body)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync(root + $"/time-anchors/{anchor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(crew, root.Replace(source.Project.ToString(), Guid.NewGuid().ToString()) + "/time-anchors", body)).StatusCode);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(root + $"/time-anchors/{anchor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await crew.GetAsync(root + $"/time-anchors/{Guid.NewGuid()}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(crew, root + "/time-anchors", body with { Unit = "SECONDS" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(crew, root + "/time-anchors", body with { ContinuityValue = Guid.NewGuid().ToString() })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Post(crew, root + "/time-anchors", new { deviceRegistrationId = device, unit = "MILLISECONDS", continuityKind = "UNAVAILABLE", serverIssuedAt = time.GetUtcNow() })).StatusCode);
        var count = await db.IdempotencyRecords.CountAsync(x => x.Operation == "h5.offline.time-anchor-create.v1");
        crew.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(crew, root + "/time-anchors", body)).StatusCode);
        Assert.Equal(count, await db.IdempotencyRecords.CountAsync(x => x.Operation == "h5.offline.time-anchor-create.v1"));
        await WebCookieTestClient.RefreshCsrf(crew);
        time.Advance(TimeSpan.FromMinutes(1));
        using var fresh = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Crew)).Email!);
        Assert.Equal(anchor, await fresh.GetFromJsonAsync<OfflineTimeAnchor>(root + $"/time-anchors/{anchor.Id}"));
        Assert.Equal(count, await db.IdempotencyRecords.CountAsync(x => x.Operation == "h5.offline.time-anchor-create.v1"));
        using var bearer = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var login = await bearer.PostAsJsonAsync("/api/v1/auth/login", new { email = (await db.Users.SingleAsync(u => u.Id == source.Crew)).Email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        Assert.Equal(anchor, await bearer.GetFromJsonAsync<OfflineTimeAnchor>(root + $"/time-anchors/{anchor.Id}"));
        using var revoked = await Post(crew, root + $"/devices/{device}/revoke", new { reason = "Revoke original device in isolated time-anchor test" });
        Assert.Equal(HttpStatusCode.Created, revoked.StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await crew.GetAsync(root + $"/time-anchors/{anchor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Post(crew, root + "/time-anchors", body, key)).StatusCode);
        await db.ProjectMembers.Where(x => x.ProjectId == source.Project && x.UserId == source.Crew)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, RoadGuardSystem.aBusinessObjects.Commons.ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await fresh.GetAsync(root + $"/time-anchors/{anchor.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(crew, root + "/time-anchors", body, key)).StatusCode);
    }
    private static string Digest(string value) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(value))).ToLowerInvariant();

    private sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        private long ticks;
        public override DateTimeOffset GetUtcNow() => now.AddTicks(Interlocked.Read(ref ticks));
        public void Advance(TimeSpan duration) => Interlocked.Add(ref ticks, duration.Ticks);
    }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? key = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString());
        return client.SendAsync(request);
    }
}
