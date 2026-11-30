using Microsoft.OpenApi;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Processing;
using RoadGuardSystem.BusinessObjects.Processing.Worker;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Processing;
using RoadGuardSystem.Repositories.Processing;
using Xunit;

namespace RoadGuardSystem.ApiTests.Processing;

public sealed class TelemetryWebReadSqlHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task CurrentPmCookieReadsExistingWorkWhileForeignOrRevokedAuthorityIsRejectedAndBearerStillWorks()
    {
        await using var db = sql.CreateDbContext(); var source = await GenuineProtectedSource.Seed(db, sql);
        var now = DateTimeOffset.UtcNow;
        var owner = await sql.CreateUserAsync("telemetry-source-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.DroneOperator);
        var foreign = await sql.CreateUserAsync("telemetry-foreign-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        var request = SurveyRequest.Create(Guid.NewGuid(), source.Project, source.Road, null, owner.Id, SurveyType.Periodic, SurveyRequestStatus.Completed, now);
        var survey = Survey.Create(Guid.NewGuid(), request.Id, source.Project, source.Route, SurveyType.Periodic, SurveyStatus.InProgress, false, null, null);
        var file = StoredFile.Create(Guid.NewGuid(), "isolated/" + Guid.NewGuid(), "video.mp4", "video/mp4", 10, new string('a', 64), owner.Id, now, null);
        var manifest = JsonSerializer.Serialize(new[] { new { fileId = file.Id, checksumSha256 = file.Checksum, sizeBytes = file.SizeBytes, purpose = "SURVEY_VIDEO" } });
        var dataset = SurveyDataVersion.Create(Guid.NewGuid(), survey.Id, 1, SurveyDataVersionStatus.ServerConfirmed, SurveyDataIntegrityStatus.Passed, now, SurveyDataConfirmationActor.Backend, manifest);
        var model = AIModelVersion.Create(Guid.NewGuid(), "WEBREAD", Guid.NewGuid().ToString("N"), "fixture/model", null, null, AIModelVersionStatus.Released, null, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, owner.Id, file.StorageUri, "SURVEY_VIDEO", file.MimeType, 10, file.Checksum, 10, now.AddHours(1));
        db.AddRange(request, survey, file, dataset, model, upload, FileScope.Create(Guid.NewGuid(), file.Id, source.Project, request.Id, owner.Id, "SURVEY_VIDEO", now));
        await db.SaveChangesAsync(); upload.StartUploading("fixture", now); await db.SaveChangesAsync(); upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now); await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
        var labels = new[] { "alligator crack", "longitudinal crack", "oblique crack", "pothole", "repair", "transverse crack" };
        var map = labels.ToDictionary(x => x, _ => "TR" + Guid.NewGuid().ToString("N"));
        foreach (var code in map.Values) db.DefectTypes.Add(RoadGuardSystem.BusinessObjects.Catalogs.DefectType.Create(code, code));
        await db.SaveChangesAsync();
        var transport = new AiVideoWorkRepository(db);
        var video = new AiVideoSource(dataset.Id, source.Project, file.Id, owner.Id, file.StorageUri, file.Checksum, file.SizeBytes);
        var job = Guid.NewGuid(); var attempt = Guid.NewGuid(); var inputManifest = "{\"source\":\"verified-video\"}";
        var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(inputManifest))).ToLowerInvariant();
        var admission = JsonSerializer.Serialize(new { projectId = source.Project, datasetId = dataset.Id, sourceVideoFileId = file.Id, jobId = job, attemptId = attempt, modelVersionId = model.Id, inputSha256 = file.Checksum, inputBytes = file.SizeBytes, inputDurationMs = 2000L, manifestHash = hash });
        var workId = await transport.PrepareAsync(video, new(job, attempt, model.Id, "config", admission, inputManifest, hash), map, default);
        var work = await transport.ClaimAsync("isolated", DateTimeOffset.UtcNow.AddSeconds(1), TimeSpan.FromMinutes(1), default);
        Assert.NotNull(work);
        work.Transition("isolated", work.CurrentAttemptId, AiVideoWorkState.Admitted, work.UpdatedAt);
        work.Transition("isolated", work.CurrentAttemptId, AiVideoWorkState.ArtifactsReady, work.UpdatedAt); await db.SaveChangesAsync();
        await transport.CompleteAsync(workId, "isolated", work.CurrentAttemptId, [new AiRegisteredArtifact(Guid.NewGuid(), new string('d', 64), 20, "application/json", "RAW_RESULT", "fixture/result.json", null, null)], [], map, work.UpdatedAt.AddSeconds(1), default);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var scope = factory.Services.CreateScope();
        Assert.IsType<AiVideoTelemetryRepository>(scope.ServiceProvider.GetRequiredService<IAiVideoTelemetryRepository>());
        var swagger = factory.Services.GetRequiredService<Swashbuckle.AspNetCore.Swagger.ISwaggerProvider>().GetSwagger("v1");
        var operation = swagger.Paths["/api/v1/projects/{projectId}/ai-videos/{workId}/telemetry"].Operations[Microsoft.OpenApi.Models.OperationType.Get];
        Assert.Contains(operation.Security, r => r.Keys.Any(k => k.Reference.Id == "Bearer"));
        Assert.Contains(operation.Security, r => r.Keys.Any(k => k.Reference.Id == "WebSession"));
        Assert.DoesNotContain(operation.Parameters, p => p.Name == "X-CSRF-TOKEN");
        Assert.DoesNotContain(swagger.Paths["/api/v1/projects/{projectId}/ai-videos/{workId}/telemetry-revisions"].Operations[Microsoft.OpenApi.Models.OperationType.Post].Security,
            r => r.Keys.Any(k => k.Reference.Id == "WebSession"));
        if (Environment.GetEnvironmentVariable("RG_WEB_READ_SWAGGER") is { } swaggerOutput)
        {
            using var document = new StringWriter(); var writer = new Microsoft.OpenApi.Writers.OpenApiJsonWriter(document);
            swagger.SerializeAsV3(writer); await File.WriteAllTextAsync(swaggerOutput, document.ToString());
        }
        var email = (await db.Users.SingleAsync(x => x.Id == source.Pm)).Email!;
        using var web = await WebCookieTestClient.Login(factory, email); web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var path = $"/api/v1/projects/{source.Project}/ai-videos/{workId}/telemetry";
        Assert.False(web.DefaultRequestHeaders.Contains("Authorization"));
        await AssertSession(web, mustChangePassword: false);
        using var read = await web.GetAsync(path); Assert.True(read.StatusCode == HttpStatusCode.OK, await read.Content.ReadAsStringAsync());
        var body = await read.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(workId, body.GetProperty("workId").GetGuid()); Assert.Equal("MISSING_TELEMETRY", body.GetProperty("status").GetString()); Assert.Equal("\"00000000-0000-0000-0000-000000000000\"", read.Headers.ETag!.Tag);
        if (Environment.GetEnvironmentVariable("RG_WEB_READ_EVIDENCE") is { } output) await File.WriteAllTextAsync(output + ".telemetry.json", body.GetRawText());
        await AssertSession(web, mustChangePassword: false);
        // Only this isolated fixture account is changed. A session 200 is intentionally
        // allowed during mandatory password change; it does not authorize telemetry.
        await db.Users.Where(x => x.Id == source.Pm).ExecuteUpdateAsync(x => x.SetProperty(u => u.MustChangePassword, true));
        await AssertSession(web, mustChangePassword: true);
        using var passwordBlocked = await web.GetAsync(path);
        Assert.Equal(HttpStatusCode.Unauthorized, passwordBlocked.StatusCode);
        Assert.Null(passwordBlocked.Headers.Location);
        Assert.Equal("auth_unauthorized", (await passwordBlocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await AssertSession(web, mustChangePassword: true);
        await db.Users.Where(x => x.Id == source.Pm).ExecuteUpdateAsync(x => x.SetProperty(u => u.MustChangePassword, false));
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync(path)).StatusCode);
        using var invalid = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false, AllowAutoRedirect = false });
        invalid.DefaultRequestHeaders.Add("Cookie", "__Host-RoadGuardSession=invalid-fixture-ticket");
        Assert.Equal(HttpStatusCode.Unauthorized, (await invalid.GetAsync(path)).StatusCode);
        using var outside = await WebCookieTestClient.Login(factory, foreign.Email!); Assert.Equal(HttpStatusCode.Forbidden, (await outside.GetAsync(path)).StatusCode);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), AllowAutoRedirect = false }); Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        using var bearer = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") }); using var login = await bearer.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" }); Assert.Equal(HttpStatusCode.OK, login.StatusCode); bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString()); Assert.Equal(HttpStatusCode.OK, (await bearer.GetAsync(path)).StatusCode);
        using var revision = await web.PostAsJsonAsync(path.Replace("/telemetry", "/telemetry-revisions"), new { }); Assert.Equal(HttpStatusCode.Unauthorized, revision.StatusCode);
        await db.ProjectMembers.Where(x => x.UserId == source.Pm && x.ProjectId == source.Project).ExecuteUpdateAsync(x => x.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(path)).StatusCode); Assert.Equal(HttpStatusCode.Forbidden, (await bearer.GetAsync(path)).StatusCode);
        using var logout = await web.PostAsJsonAsync("/api/v1/auth/web/logout", new { }); // Missing CSRF cannot invalidate session.
        Assert.Equal(HttpStatusCode.Forbidden, logout.StatusCode); await WebCookieTestClient.RefreshCsrf(web);
        using var logoutRequest = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/web/logout") { Content = JsonContent.Create(new { }) };
        logoutRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        using var actualLogout = await web.SendAsync(logoutRequest); Assert.True(actualLogout.IsSuccessStatusCode, await actualLogout.Content.ReadAsStringAsync());
        Assert.Equal(HttpStatusCode.Unauthorized, (await web.GetAsync(path)).StatusCode);
    }

    private static async Task AssertSession(HttpClient client, bool mustChangePassword)
    {
        using var response = await client.GetAsync("/api/v1/auth/web/session");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Null(response.Headers.Location);
        Assert.Equal(mustChangePassword,
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("mustChangePassword").GetBoolean());
    }
}
