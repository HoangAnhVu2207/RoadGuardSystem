using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Cases;

[Collection(AuthenticationApiFixture.Name)]
public sealed class CaseReportPreviewHttpTests(AuthenticationSqlServerFixture sql)
{
    private readonly PreviewClock clock = new();
    private readonly Photos photos = new();

    [Fact]
    public async Task SupervisorCanReadOnlyTheirOwnUnexpiredPreviewOfTheRequestedPhoto()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var other = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var source = await Intake();
        var foreign = await Intake();
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, supervisor.Email!);
        using var second = await WebCookieTestClient.Login(factory, other.Email!);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var path = source.Path(source.Original);
        var preview = await Preview(client, path);
        var url = preview.GetProperty("contentUrl").GetString()!;
        Assert.StartsWith(path + "/content?", url);
        Assert.DoesNotContain("private/", url);
        Assert.Equal("image/jpeg", preview.GetProperty("mediaType").GetString());
        var expires = preview.GetProperty("expiresAt").GetDateTimeOffset();
        Assert.True(expires > clock.Now);
        Assert.Equal(0, photos.Reads);
        await Denied(anonymous, path, HttpStatusCode.Unauthorized, "unauthenticated");
        await Denied(anonymous, url, HttpStatusCode.Unauthorized, "unauthenticated");
        await Denied(pm, path, HttpStatusCode.Forbidden, "access_forbidden");
        await Denied(second, url);
        await Denied(client, path + "/content");
        await Denied(client, url + "bad");
        await Denied(client, url.Replace(source.Original.ToString(), source.Supplement.ToString(), StringComparison.Ordinal));
        await Denied(client, source.Path(foreign.Original));
        await Denied(client, foreign.Path(foreign.Original).Replace(foreign.Case.ToString(), source.Case.ToString(), StringComparison.Ordinal));
        Assert.Equal(0, photos.Reads);
        using var content = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.OK, content.StatusCode);
        Assert.True(content.Headers.CacheControl!.NoStore);
        Assert.Equal("image/jpeg", content.Content.Headers.ContentType!.MediaType);
        Assert.Equal(source.Original.ToByteArray(), await content.Content.ReadAsByteArrayAsync());
        var more = await Preview(client, source.Path(source.Supplement));
        Assert.Equal(source.Supplement.ToByteArray(), await client.GetByteArrayAsync(more.GetProperty("contentUrl").GetString()));
        var inbox = await client.GetFromJsonAsync<JsonElement>($"/api/v1/operations/routing-inbox?search={source.Report}&sort=queuedAtDesc");
        Assert.Equal(source.Supplement, inbox.GetProperty("items")[0].GetProperty("photoFileId").GetGuid());
        await Denied(second, url + "&thumbnail=true");
        using var invalidImage = await client.GetAsync(url + "&thumbnail=true");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, invalidImage.StatusCode);
        var reads = photos.Reads;
        clock.Now = expires;
        await Denied(client, url);
        Assert.Equal(reads, photos.Reads);
    }

    [Fact]
    public async Task FreshReadRechecksActiveLinkReportAndVerifiedFileBeforeOpeningStorage()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var source = await Intake();
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, supervisor.Email!);
        var path = source.Path(source.Original);
        var first = await Preview(client, path);
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE Reports SET Revision = Revision + 1 WHERE Id = {source.Report}");
        await Denied(client, first.GetProperty("contentUrl").GetString()!);
        var fresh = await Preview(client, path);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE UploadSessions SET FailureCode = 'fixture_version_drift' WHERE FileId = {source.Original}");
        await Denied(client, fresh.GetProperty("contentUrl").GetString()!, HttpStatusCode.Forbidden, "evidence_forbidden");
        await Denied(client, path, HttpStatusCode.Forbidden, "evidence_forbidden");
        var supplement = await Preview(client, source.Path(source.Supplement));
        await db.Set<HuyCaseReportLink>().Where(x => x.CaseId == source.Case && x.ReportId == source.Report)
            .ExecuteUpdateAsync(u => u.SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        await Denied(client, supplement.GetProperty("contentUrl").GetString()!);
        await Denied(client, source.Path(source.Supplement));
        Assert.Equal(0, photos.Reads);
    }

    [Fact]
    public async Task PreviewRejectsAnUnverifiedUploadAndAnotherReportersFile()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var source = await Intake(invalidFiles: true);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, supervisor.Email!);
        await Denied(client, source.Path(source.Original), HttpStatusCode.Forbidden, "evidence_forbidden");
        await Denied(client, source.Path(source.Supplement));
        Assert.Equal(0, photos.Reads);
    }

    [Fact]
    public async Task RoutingPhotosStopWorkingWhenCaseIsAssignedOrSupervisorIsSuspended()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var source = await Intake();
        var other = await Intake();
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, supervisor.Email!);
        var assessment = await client.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{source.Case}/routing?reportId={source.Report}");
        var ids = assessment.GetProperty("photoFileIds").EnumerateArray().Select(x => x.GetGuid()).ToArray();
        Assert.Contains(source.Original, ids);
        Assert.Contains(source.Supplement, ids);
        var issued = await Preview(client, source.Path(ids[0]));
        await using var db = sql.CreateDbContext();
        var project = Project.Create(Guid.NewGuid(), $"W41-{Guid.NewGuid():N}", "Preview", null, 32648, null, null, clock.Now);
        db.Projects.Add(project);
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == source.Case);
        incident.Triage(project.Id, CaseVerificationMethod.Field, "Assigned", clock.Now);
        await db.SaveChangesAsync();
        await Denied(client, issued.GetProperty("contentUrl").GetString()!);
        await Denied(client, source.Path(ids[0]));

        var revoked = await Preview(client, other.Path(other.Original));
        await db.Users.Where(u => u.Id == supervisor.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, UserStatus.Suspended));
        await Denied(client, revoked.GetProperty("contentUrl").GetString()!, HttpStatusCode.Unauthorized, "unauthenticated");
        await Denied(client, other.Path(other.Original), HttpStatusCode.Unauthorized, "unauthenticated");
        Assert.Equal(0, photos.Reads);
    }

    private static async Task<JsonElement> Preview(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(3, result.EnumerateObject().Count());
        return result;
    }

    private static async Task Denied(HttpClient client, string path, HttpStatusCode status = HttpStatusCode.NotFound,
        string code = "not_found")
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType!.MediaType);
        var error = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(code, error.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(error.GetProperty("correlationId").GetString()));
    }

    private AuthenticationWebApplicationFactory Factory() => new(sql.ConnectionString, configureTestServices: services =>
    {
        services.RemoveAll<TimeProvider>();
        services.AddSingleton<TimeProvider>(clock);
        services.RemoveAll<IUploadObjectStorage>();
        services.AddSingleton<IUploadObjectStorage>(photos);
    });

    private Task<RoadGuardSystem.BusinessObjects.Identity.ApplicationUser> User(UserRoleCode role) =>
        sql.CreateUserAsync($"preview-{Guid.NewGuid():N}", "Current1!", role);

    private sealed record Source(Guid Case, Guid Report, Guid Original, Guid Supplement)
    {
        public string Path(Guid file) => $"/api/v1/cases/{Case}/reports/{Report}/files/{file}";
    }

    private async Task<Source> Intake(bool invalidFiles = false)
    {
        var owner = (await User(UserRoleCode.Reporter)).Id;
        await using var db = sql.CreateDbContext();
        var now = clock.Now;
        async Task<VerifiedEvidenceReference> Photo(Guid uploader, bool verified)
        {
            var id = Guid.NewGuid();
            var file = StoredFile.Create(id, $"private/{id:N}", "source.jpg", "image/jpeg", 16,
                new string('a', 64), uploader, now, null);
            var upload = UploadSession.Create(Guid.NewGuid(), id, uploader, file.StorageUri, "REPORT_PHOTO",
                file.MimeType, file.SizeBytes, file.Checksum, 8388608, now.AddHours(1));
            upload.StartUploading("photo", now);
            db.AddRange(file, FileScope.CreatePrivate(Guid.NewGuid(), id, uploader, now), upload);
            await db.SaveChangesAsync();
            if (verified)
            {
                upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
                await db.SaveChangesAsync();
                upload.MarkVerified();
                await db.SaveChangesAsync();
            }
            return VerifiedEvidenceReference.Create(Guid.NewGuid(), id, Convert.ToBase64String(upload.RowVersion), owner);
        }
        var original = await Photo(owner, !invalidFiles);
        var supplement = await Photo(invalidFiles ? (await User(UserRoleCode.Reporter)).Id : owner, true);
        var report = Report.Create(Guid.NewGuid(), owner, "Road surface", now, [original]);
        report.AddSupplement(Guid.NewGuid(), "Closer view", [supplement], now.AddSeconds(1));
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        db.AddRange(report, incident, new HuyCaseReportLink
        { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        return new(incident.Id, report.Id, original.FileId, supplement.FileId);
    }

    private sealed class PreviewClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = DateTimeOffset.UtcNow;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private sealed class Photos : IUploadObjectStorage
    {
        public int Reads { get; private set; }
        public Task<Stream> OpenReadAsync(string key, CancellationToken token = default)
        {
            Reads++;
            return Task.FromResult<Stream>(new MemoryStream(Guid.ParseExact(key["private/".Length..], "N").ToByteArray()));
        }
        public Task<string> InitiateAsync(string key, string mediaType, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string uploadId,
            IReadOnlyList<int> parts, DateTimeOffset expiresAt, CancellationToken token = default) => throw new NotSupportedException();
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken token = default) => throw new NotSupportedException();
    }
}
