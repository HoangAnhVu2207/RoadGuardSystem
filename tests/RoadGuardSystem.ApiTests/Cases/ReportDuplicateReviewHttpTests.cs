using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Reports;
using Xunit;

namespace RoadGuardSystem.ApiTests.Cases;

[Collection(ReportDuplicateSqlFixture.Name)]
public sealed class ReportDuplicateReviewHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task WorkerProposesAfterTriageAndSupplementAndPmLinksOnlySelections()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var outsider = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var project = Guid.NewGuid();
        var foreignProject = Guid.NewGuid();
        await using (var db = sql.CreateDbContext())
        {
            foreach (var id in new[] { project, foreignProject })
                db.Projects.Add(Project.Create(id, "DUP-" + id.ToString("N"), "Duplicate review", null, 32648,
                    new(2026, 1, 1), new(2027, 1, 1), DateTimeOffset.UtcNow));
            db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project, manager.Id, new(2026, 1, 1)));
            db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), foreignProject, outsider.Id, new(2026, 1, 1)));
            await db.SaveChangesAsync();
        }

        var path = $"/api/v1/projects/{project}/report-link-suggestions";
        await using var baseFactory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using (var disabled = await Login(baseFactory, manager.Email!))
        using (var response = await disabled.GetAsync(path))
        {
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.Equal("feature_disabled", (await Json(response)).GetProperty("code").GetString());
        }

        await using var factory = baseFactory.WithWebHostBuilder(builder => builder.UseSetting(ReportDuplicateReview.FeatureKey, "true"));
        using var pm = await Login(factory, manager.Email!);
        using var wrong = await Login(factory, outsider.Email!);
        using var staff = await Login(factory, sup.Email!);
        using var citizen = await Login(factory, reporter.Email!);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
        foreach (var denied in new[] { wrong, staff, citizen })
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync(path)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync(path + "?limit=51")).StatusCode);

        var a = await Intake(citizen, reporter.Id, "Source", 10.5000m);
        var b = await Intake(citizen, reporter.Id, "Selected", null);
        var c = await Intake(citizen, reporter.Id, "Unchecked", 10.5004m);
        var foreign = await Intake(citizen, reporter.Id, "Cross-project candidate", 10.5001m);
        var far = await Intake(citizen, reporter.Id, "Too far", 10.503m);
        Assert.Empty((await Get(pm, path)).GetProperty("items").EnumerateArray());
        foreach (var item in new[] { a, b, c, far }) await Triage(staff, item.CaseId, project);
        await Triage(staff, foreign.CaseId, foreignProject);

        var initial = await WaitFor(pm, path, items => items.Length == 1 && IsPair(items[0], a.ReportId, c.ReportId));
        Assert.DoesNotContain(initial, item => ContainsReport(item, b.ReportId) || ContainsReport(item, foreign.ReportId) || ContainsReport(item, far.ReportId));

        using (var report = await citizen.GetAsync($"/api/v1/reports/{b.ReportId}"))
        {
            report.EnsureSuccessStatusCode();
            var evidence = await Evidence(reporter.Id, 10.5002m);
            var key = Guid.NewGuid().ToString("N");
            var url = $"/api/v1/reports/{b.ReportId}/supplements";
            using var added = await Command(citizen, url, new { description = "GPS evidence", evidence = new[] { evidence } }, report.Headers.ETag!.Tag, key);
            Assert.Equal(HttpStatusCode.OK, added.StatusCode);
            using var replay = await Command(citizen, url, new { description = "GPS evidence", evidence = new[] { evidence } }, report.Headers.ETag.Tag, key);
            Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        }

        var queued = await WaitFor(pm, path, items => items.Length == 3 && items.Any(row => IsPair(row, a.ReportId, b.ReportId)));
        Assert.Equal(3, queued.Select(row => row.GetProperty("suggestionId").GetGuid()).Distinct().Count());
        Assert.All(queued, item =>
        {
            Assert.Equal("POSSIBLE_SAME_INCIDENT", item.GetProperty("relationship").GetString());
            Assert.InRange(item.GetProperty("distanceMeters").GetDouble(), 0, 100);
            Assert.False(item.TryGetProperty("latitude", out _));
            Assert.False(item.TryGetProperty("signedUrl", out _));
        });

        using var web = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = true });
        await WebCookieTestClient.RefreshCsrf(web);
        using var webLogin = await web.PostAsJsonAsync("/api/v1/auth/web/login", new { email = manager.Email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, webLogin.StatusCode);
        web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        var firstPage = await Get(web, path + "?limit=1");
        var next = firstPage.GetProperty("nextCursor").GetString();
        Assert.NotNull(next);
        var nextPageUrl = path + "?limit=1&cursor=" + Uri.EscapeDataString(next!);
        var secondPage = await Get(pm, nextPageUrl);
        Assert.NotEqual(firstPage.GetProperty("items")[0].GetProperty("suggestionId").GetGuid(),
            secondPage.GetProperty("items")[0].GetProperty("suggestionId").GetGuid());
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync(nextPageUrl.Replace("limit=1", "limit=2", StringComparison.Ordinal))).StatusCode);

        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(2L, await db.Set<ReportDuplicateScanWork>().Where(x => x.ProjectId == project && x.ReportId == b.ReportId)
                .Select(x => x.Generation).SingleAsync()); // triage plus one supplement; replay creates no generation
            Assert.Equal(3, await db.Set<ReportDuplicateSuggestion>().CountAsync(x => x.ProjectId == project));
            Assert.False(await db.Set<CaseReportLinkHistory>().AnyAsync(x => x.FromCaseId == b.CaseId || x.ToCaseId == a.CaseId));
        }

        using var target = await pm.GetAsync($"/api/v1/cases/{a.CaseId}");
        using var source = await pm.GetAsync($"/api/v1/cases/{b.CaseId}");
        target.EnsureSuccessStatusCode(); source.EnsureSuccessStatusCode();
        var linkPath = $"/api/v1/cases/{a.CaseId}/report-links";
        var keyLink = Guid.NewGuid().ToString("N");
        var body = new
        {
            reportIds = new[] { b.ReportId },
            sourceCaseVersions = new Dictionary<Guid, string> { [b.CaseId] = (await Json(source)).GetProperty("version").GetString()! },
            reason = "PM compared selected photos"
        };
        using var linked = await Command(pm, linkPath, body, target.Headers.ETag!.Tag, keyLink);
        Assert.Equal(HttpStatusCode.OK, linked.StatusCode);
        using var repeated = await Command(pm, linkPath, body, target.Headers.ETag.Tag, keyLink);
        Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);
        Assert.DoesNotContain((await Get(pm, path)).GetProperty("items").EnumerateArray(), item => IsPair(item, a.ReportId, b.ReportId));
        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(a.CaseId, await db.Set<HuyCaseReportLink>().Where(x => x.ReportId == b.ReportId && x.EndedAt == null)
                .Select(x => x.CaseId).SingleAsync());
            Assert.Equal(c.CaseId, await db.Set<HuyCaseReportLink>().Where(x => x.ReportId == c.ReportId && x.EndedAt == null)
                .Select(x => x.CaseId).SingleAsync());
            Assert.Equal(1, await db.Set<CaseReportLinkHistory>().CountAsync(x => x.FromCaseId == b.CaseId && x.ToCaseId == a.CaseId));
            Assert.False(await db.Defects.AnyAsync(x => x.ProjectId == project));
        }
    }

    [Fact]
    public async Task WorkRollbackExpiredLeaseAndNewGenerationCannotPublishStaleResults()
    {
        var isolated = new AuthenticationSqlServerFixture();
        await isolated.InitializeAsync();
        try { await ExerciseLeaseAndMigration(isolated); }
        finally { await isolated.DisposeAsync(); }
    }

    private static async Task ExerciseLeaseAndMigration(AuthenticationSqlServerFixture isolated)
    {
        const string target = "20261220191419_ReportDuplicateReview";
        const string previous = "20261220112707_DefectGroupMeasurementBatch";
        await using (var schema = isolated.CreateDbContext())
        {
            var migrator = schema.GetService<IMigrator>();
            await migrator.MigrateAsync(previous);
            Assert.Equal(target, (await schema.Database.GetPendingMigrationsAsync()).First());
            await migrator.MigrateAsync();
            Assert.False(schema.Database.HasPendingModelChanges());
        }
        await using var baseFactory = new AuthenticationWebApplicationFactory(isolated.ConnectionString);
        await using var factory = baseFactory
            .WithWebHostBuilder(builder => builder.UseSetting(ReportDuplicateReview.FeatureKey, "true")
                .ConfigureServices(services =>
                {
                    var worker = services.SingleOrDefault(item => item.ImplementationType == typeof(RoadGuardSystem.API.Workers.ReportDuplicateScanWorker));
                    if (worker is not null) services.Remove(worker);
                }));
        await using var scope = factory.Services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<RoadGuardSystem.Repositories.RoadGuardDbContext>();
        var enqueuer = scope.ServiceProvider.GetRequiredService<IReportDuplicateScanEnqueuer>();
        var repository = scope.ServiceProvider.GetRequiredService<IReportDuplicateReviewRepository>();
        var project = Guid.NewGuid();
        var report = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await using (var transaction = await db.Database.BeginTransactionAsync())
        {
            await enqueuer.EnqueueAsync(project, [report], now, default);
            await transaction.RollbackAsync();
        }
        Assert.False(await db.Set<ReportDuplicateScanWork>().AnyAsync(x => x.ProjectId == project));
        await Enqueue();
        await using var competingScope = factory.Services.CreateAsyncScope();
        var competingRepository = competingScope.ServiceProvider.GetRequiredService<IReportDuplicateReviewRepository>();
        var claims = await Task.WhenAll(repository.ClaimAsync(now, TimeSpan.FromSeconds(1), default),
            competingRepository.ClaimAsync(now, TimeSpan.FromSeconds(1), default));
        var first = Assert.Single(claims.OfType<ReportDuplicateLease>());
        Assert.Equal(report, first.ReportId);
        Assert.Null(await repository.ClaimAsync(now, TimeSpan.FromSeconds(1), default));
        var replacement = await repository.ClaimAsync(now.AddSeconds(2), TimeSpan.FromMinutes(1), default);
        Assert.NotNull(replacement);
        Assert.NotEqual(first.Token, replacement.Token);
        Assert.False(await repository.ScanAsync(first, now, 100, 20, default));
        await Enqueue();
        Assert.False(await repository.ScanAsync(replacement, now, 100, 20, default));
        var current = await repository.ClaimAsync(now, TimeSpan.FromMinutes(1), default);
        Assert.NotNull(current);
        Assert.Equal(2, current.Generation);
        Assert.True(await repository.ScanAsync(current, now, 100, 20, default));
        Assert.False(await db.Set<ReportDuplicateSuggestion>().AnyAsync(x => x.ProjectId == project));
        Assert.Equal("no_eligible_evidence", await db.Set<ReportDuplicateScanWork>().Where(x => x.ProjectId == project)
            .Select(x => x.LastCode).SingleAsync());
        await using (var schema = isolated.CreateDbContext())
        {
            var migration = schema.GetService<IMigrator>();
            await migration.MigrateAsync(target);
            Assert.Equal(53292, (await Assert.ThrowsAsync<SqlException>(() => migration.MigrateAsync(previous))).Number);
            Assert.Equal(target, (await schema.Database.GetAppliedMigrationsAsync()).Last());
            await migration.MigrateAsync();
            Assert.Empty(await schema.Database.GetPendingMigrationsAsync());
        }

        async Task Enqueue()
        {
            await using var transaction = await db.Database.BeginTransactionAsync();
            await enqueuer.EnqueueAsync(project, [report], now, default);
            await transaction.CommitAsync();
        }
    }

    private Task<RoadGuardSystem.BusinessObjects.Identity.ApplicationUser> User(UserRoleCode role)
        => sql.CreateUserAsync("DUP-" + Guid.NewGuid().ToString("N"), "Current1!", role);

    private async Task<(Guid CaseId, Guid ReportId)> Intake(HttpClient reporter, Guid owner, string description, decimal? latitude)
    {
        using var created = await Command(reporter, "/api/v1/reports", new { description, evidence = new[] { await Evidence(owner, latitude) } });
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var id = (await Json(created)).GetProperty("id").GetGuid();
        await using var db = sql.CreateDbContext();
        return (await db.Set<HuyCaseReportLink>().Where(link => link.ReportId == id).Select(link => link.CaseId).SingleAsync(), id);
    }

    private async Task<object> Evidence(Guid owner, decimal? latitude)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var file = StoredFile.Create(Guid.NewGuid(), "private/" + Guid.NewGuid().ToString("N"), "fixture.jpg",
            "image/jpeg", 4, new string('a', 64), owner, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, owner, file.StorageUri, "REPORT_PHOTO", "image/jpeg", 4,
            new string('a', 64), 8388608, now.AddHours(24));
        db.Files.Add(file);
        db.FileScopes.Add(FileScope.CreatePrivate(Guid.NewGuid(), file.Id, owner, now));
        db.UploadSessions.Add(upload);
        await db.SaveChangesAsync();
        upload.StartUploading("fixture", now);
        await db.SaveChangesAsync();
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
        await db.SaveChangesAsync();
        upload.MarkVerified();
        await db.SaveChangesAsync();
        var fileVersion = Convert.ToBase64String(upload.RowVersion);
        return latitude is null ? new { fileId = file.Id, fileVersion, locationSource = "UNKNOWN" }
            : new
            {
                fileId = file.Id,
                fileVersion,
                locationSource = "CAPTURE",
                capturedAt = now.AddMinutes(-1),
                location = new { latitude, longitude = 106.25m, accuracyMeters = 4m }
            };
    }

    private static async Task Triage(HttpClient client, Guid caseId, Guid projectId)
    {
        using var read = await client.GetAsync($"/api/v1/cases/{caseId}");
        read.EnsureSuccessStatusCode();
        using var change = await Command(client, $"/api/v1/cases/{caseId}/triage",
            new { projectId, verificationMethod = "EXISTING_EVIDENCE", reason = "Assign verified report scope" }, read.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, change.StatusCode);
    }

    private static async Task<HttpClient> Login(WebApplicationFactory<Program> factory, string email)
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await Json(login)).GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<HttpResponseMessage> Command(HttpClient client, string path, object body, string? etag = null, string? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString("N"));
        if (etag is not null) request.Headers.Add("If-Match", etag);
        return await client.SendAsync(request);
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl?.NoStore);
        return await Json(response);
    }

    private static Task<JsonElement> Json(HttpResponseMessage response) => response.Content.ReadFromJsonAsync<JsonElement>();
    private static bool ContainsReport(JsonElement row, Guid id) => new[] { "source", "candidate" }
        .Any(side => row.GetProperty(side).GetProperty("reportId").GetGuid() == id);
    private static bool IsPair(JsonElement row, Guid left, Guid right) => ContainsReport(row, left) && ContainsReport(row, right);

    private static async Task<JsonElement[]> WaitFor(HttpClient client, string path, Func<JsonElement[], bool> predicate)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!timeout.IsCancellationRequested)
        {
            var items = (await Get(client, path)).GetProperty("items").EnumerateArray().ToArray();
            if (predicate(items)) return items;
            await Task.Delay(200, timeout.Token);
        }
        throw new TimeoutException("The duplicate worker did not produce the expected rows.");
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class ReportDuplicateSqlFixture : ICollectionFixture<AuthenticationSqlServerFixture>
{
    public const string Name = "Report duplicate isolated SQL HTTP collection";
}
