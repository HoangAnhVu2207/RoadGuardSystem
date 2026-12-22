using System.Net;
using System.Net.Http.Headers;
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
public sealed class CaseReportDetailsHttpTests(AuthenticationSqlServerFixture sql, Xunit.Abstractions.ITestOutputHelper output)
{
    [Fact]
    public async Task PreviewCoalescesColdReadsRejectsCorruptionAndRechecksUnlinkedEvidence()
    {
        var bytes = await EvidenceImageFixture.GenerateImageAsync("image/jpeg", "128x96");
        var storage = new PhotoStorage { Image = bytes };
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services =>
            {
                services.RemoveAll<IUploadObjectStorage>();
                services.AddSingleton<IUploadObjectStorage>(storage);
            });
        var owner = await User(UserRoleCode.Reporter);
        var supervisor = await User(UserRoleCode.Supervisor);
        using var client = await Client(factory, supervisor.Email!);
        async Task<string> NewPath()
        {
            var photo = await Intake(owner.Id, false, image: bytes);
            return $"/api/v1/cases/{photo.CaseId}/reports/{photo.ReportId}/evidence/{photo.EvidenceId}/content?imagePreview=640";
        }

        var first = await NewPath();
        var images = await Task.WhenAll(Enumerable.Range(0, 10).Select(_ => client.GetByteArrayAsync(first)));
        Assert.All(images, image => Assert.Equal(images[0], image));
        Assert.Equal(1, storage.Reads);

        var corrupt = await NewPath();
        storage.Image = [.. bytes];
        storage.Image[8] ^= 1;
        using var bad = await client.GetAsync(corrupt);
        Assert.Equal(HttpStatusCode.ServiceUnavailable, bad.StatusCode);
        Assert.Contains("preview_unavailable", await bad.Content.ReadAsStringAsync());
        Assert.Equal(2, storage.Reads);
        storage.Image = bytes;
        Assert.Equal(images[0], await client.GetByteArrayAsync(corrupt));
        Assert.Equal(3, storage.Reads);

        var removed = await Intake(owner.Id, false, image: bytes);
        storage.OnRead = async () =>
        {
            await using var db = sql.CreateDbContext();
            await db.Set<HuyCaseReportLink>().Where(x => x.CaseId == removed.CaseId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        };
        var path = $"/api/v1/cases/{removed.CaseId}/reports/{removed.ReportId}/evidence/{removed.EvidenceId}/content?imagePreview=640";
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(4, storage.Reads);
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(path)).StatusCode);
        Assert.Equal(4, storage.Reads);
    }

    [Fact]
    public async Task SixDistinctEvidencePreviewsReducePayloadAndPreserveOriginals()
    {
        sql.GetOwnedSeedDatabaseIdentity();
        await using var minio = await OwnedWebMinio.StartAsync(createBucket: true);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: minio.Configure, allowExternalStorage: true);
        var supervisor = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        using var web = await WebCookieTestClient.Login(factory, supervisor.Email!);
        var jpeg = await EvidenceImageFixture.GenerateImageAsync("image/jpeg", "3072x2304");
        var paths = new List<string>();
        for (byte i = 0; i < 6; i++)
        {
            byte[] bytes = [255, 216, 255, 254, 0, 3, i, .. jpeg.AsSpan(2)];
            var photo = await Intake(reporter.Id, false, image: bytes, storage: factory.Services);
            paths.Add($"/api/v1/cases/{photo.CaseId}/reports/{photo.ReportId}/evidence/{photo.EvidenceId}/content");
        }
        async Task<(long Length, long Milliseconds)> Batch(string query)
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var images = await Task.WhenAll(paths.Select(path => web.GetByteArrayAsync(path + query)));
            return (images.Sum(x => x.LongLength), watch.ElapsedMilliseconds);
        }
        var original = await Batch("");
        var cold = await Batch("?imagePreview=640");
        Assert.Equal(6L * (jpeg.Length + 5), original.Length);
        Assert.True(cold.Length < original.Length * 0.15);
        var runs = new List<long>();
        var samples = Environment.GetEnvironmentVariable("RG_PREVIEW_BENCHMARK") == "1" ? 30 : 1;
        for (var i = 0; i < samples; i++)
        {
            var warm = await Batch("?imagePreview=640");
            Assert.Equal(cold.Length, warm.Length);
            runs.Add(warm.Milliseconds);
        }
        runs.Sort();
        output.WriteLine($"six originals={original.Length} originalMs={original.Milliseconds} preview={cold.Length} coldMs={cold.Milliseconds} samples={samples} warmP50Ms={runs[(samples - 1) / 2]} warmP95Ms={runs[(int)Math.Ceiling(samples * 0.95) - 1]}");
    }

    [Fact]
    public async Task PrivateImagePreviewUsesVerifiedMinioOriginalAndRechecksAuthority()
    {
        sql.GetOwnedSeedDatabaseIdentity();
        await using var minio = await OwnedWebMinio.StartAsync(createBucket: true);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: minio.Configure, allowExternalStorage: true);
        var supervisor = await User(UserRoleCode.Supervisor);
        var owner = await User(UserRoleCode.Reporter);
        var manager = await User(UserRoleCode.ProjectManager);
        var project = Guid.NewGuid();
        await using var db = sql.CreateDbContext();
        db.Projects.Add(Project.Create(project, "IMG-" + Guid.NewGuid().ToString("N"), "Preview", null,
            32648, new(2026, 1, 1), new(2027, 1, 1), DateTimeOffset.UtcNow));
        db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project, manager.Id, new(2026, 1, 1)));
        await db.SaveChangesAsync();
        using var sup = await Client(factory, supervisor.Email!);
        using var web = await WebCookieTestClient.Login(factory, manager.Email!);
        using var outsider = await Client(factory, owner.Email!);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });

        foreach (var mime in new[] { "image/jpeg", "image/png" })
        {
            var bytes = await EvidenceImageFixture.GenerateImageAsync(mime);
            var photo = await Intake(owner.Id, true, image: bytes, mediaType: mime, storage: factory.Services);
            await Triage(sup, photo.CaseId, project);
            var path = $"/api/v1/cases/{photo.CaseId}/reports";
            var report = Assert.Single((await Get(web, path)).GetProperty("items").EnumerateArray());
            var item = Assert.Single(report.GetProperty("originalEvidence").EnumerateArray());
            var url = item.GetProperty("contentPath").GetString()!;
            var version = item.GetProperty("fileVersion").GetString()!;
            var preview = url + "?imagePreview=640&sourceVersion=" + Uri.EscapeDataString(version);
            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(preview)).StatusCode);
            Assert.Equal(HttpStatusCode.BadRequest, (await web.GetAsync(url + "?imagePreview=9000")).StatusCode);
            Assert.Equal(HttpStatusCode.PreconditionFailed, (await web.GetAsync(preview + "x")).StatusCode);
            using var original = await web.GetAsync(url);
            Assert.Equal(bytes, await original.Content.ReadAsByteArrayAsync());
            var watch = System.Diagnostics.Stopwatch.StartNew();
            using var first = await web.GetAsync(preview);
            var cold = watch.ElapsedMilliseconds;
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal("image/webp", first.Content.Headers.ContentType!.MediaType);
            Assert.True(first.Headers.CacheControl!.NoStore);
            var small = await first.Content.ReadAsByteArrayAsync();
            Assert.True(small.AsSpan(0, 4).SequenceEqual("RIFF"u8));
            Assert.True(small.AsSpan(8, 4).SequenceEqual("WEBP"u8));
            Assert.True(small.Length < bytes.Length);
            Assert.NotEqual(original.Headers.ETag, first.Headers.ETag);
            watch.Restart();
            var batch = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => sup.GetByteArrayAsync(preview)));
            output.WriteLine($"{mime} original={bytes.Length} preview={small.Length} coldMs={cold} warmSixMs={watch.ElapsedMilliseconds}");
            Assert.All(batch, row => Assert.Equal(small, row));
            Assert.Equal(HttpStatusCode.Forbidden, (await outsider.GetAsync(preview)).StatusCode);
            var supplement = report.GetProperty("supplements")[0].GetProperty("evidence")[0].GetProperty("contentPath").GetString();
            Assert.Equal(small, await web.GetByteArrayAsync(supplement + "?imagePreview=640"));
            Assert.Equal(bytes, await web.GetByteArrayAsync(url));
            await db.Set<HuyCaseReportLink>().Where(x => x.CaseId == photo.CaseId && x.ReportId == photo.ReportId)
                .ExecuteUpdateAsync(s => s.SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
            Assert.Equal(HttpStatusCode.NotFound, (await web.GetAsync(preview)).StatusCode);
        }
    }

    [Fact]
    public async Task RuntimeOpenApiListsCaseReportDetailAndPrivateContentRoutes()
    {
        await using var factory = new CustomWebApplicationFactory("Development");
        using var client = factory.CreateClient();
        using var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var paths = document.RootElement.GetProperty("paths");
        var list = paths.GetProperty("/api/v1/cases/{caseId}/reports").GetProperty("get");
        Assert.True(list.GetProperty("responses").TryGetProperty("200", out _));
        Assert.True(list.GetProperty("responses").TryGetProperty("409", out _));
        Assert.True(list.GetProperty("responses").TryGetProperty("412", out _));
        Assert.Contains("current account", list.GetProperty("description").GetString());
        var content = paths.GetProperty("/api/v1/cases/{caseId}/reports/{reportId}/evidence/{evidenceId}/content")
            .GetProperty("get");
        Assert.True(content.GetProperty("responses").TryGetProperty("200", out _));
        Assert.Equal("binary", content.GetProperty("responses").GetProperty("200").GetProperty("content")
            .GetProperty("image/jpeg").GetProperty("schema").GetProperty("format").GetString());
        var previewRoutes = paths.EnumerateObject().Where(route =>
            route.Value.TryGetProperty("get", out var get) && get.TryGetProperty("parameters", out var parameters) &&
            parameters.EnumerateArray().Any(x => x.GetProperty("name").GetString() == "imagePreview")).ToArray();
        Assert.Equal(5, previewRoutes.Length);
        foreach (var route in previewRoutes)
            Assert.Equal("binary", route.Value.GetProperty("get").GetProperty("responses").GetProperty("200")
                .GetProperty("content").GetProperty("image/webp").GetProperty("schema").GetProperty("format").GetString());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        Assert.True(schemas.TryGetProperty("CaseReportDetailPageDto", out _));
        Assert.True(schemas.TryGetProperty("CaseReportEvidenceDto", out _));
        var matches = paths.GetProperty("/api/v1/projects/{projectId}/reports/{reportId}/possible-matches").GetProperty("get");
        foreach (var status in new[] { "200", "400", "401", "403", "404", "409" })
            Assert.True(matches.GetProperty("responses").TryGetProperty(status, out _));
        var security = matches.GetProperty("security").EnumerateArray().ToArray();
        Assert.Contains(security, scheme => scheme.TryGetProperty("Bearer", out _));
        Assert.Contains(security, scheme => scheme.TryGetProperty("WebSession", out _));
        Assert.True(schemas.TryGetProperty("PossibleReportMatchPageDto", out _));
    }

    [Fact]
    public async Task CurrentReporterContactEvidenceAndCaseAuthorityFollowActiveLinks()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var outsider = await User(UserRoleCode.ProjectManager);
        var reporterA = await User(UserRoleCode.Reporter);
        var reporterB = await User(UserRoleCode.Reporter);
        var project = Guid.NewGuid();
        await using (var db = sql.CreateDbContext())
        {
            db.Projects.Add(Project.Create(project, "DETAIL-" + Guid.NewGuid().ToString("N"), "Case details", null,
                32648, new(2026, 1, 1), new(2027, 1, 1), DateTimeOffset.UtcNow));
            db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project, pm.Id, new(2026, 1, 1)));
            await db.SaveChangesAsync();
        }
        var a = await Intake(reporterA.Id, true);
        var b = await Intake(reporterB.Id, false);
        var storage = new PhotoStorage();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString,
            configureTestServices: services => { services.RemoveAll<IUploadObjectStorage>(); services.AddSingleton<IUploadObjectStorage>(storage); });
        using var supervisor = await Client(factory, sup.Email!);
        using var manager = await Client(factory, pm.Email!);
        using var wrongPm = await Client(factory, outsider.Email!);
        using var reporter = await Client(factory, reporterA.Email!);
        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        var aPath = $"/api/v1/cases/{a.CaseId}/reports";
        var bPath = $"/api/v1/cases/{b.CaseId}/reports";
        var unassigned = await Get(supervisor, aPath);
        Assert.Equal(a.ReportId, Assert.Single(unassigned.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(aPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.GetAsync(aPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(aPath)).StatusCode);
        await Triage(supervisor, a.CaseId, project);
        await Triage(supervisor, b.CaseId, project);
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongPm.GetAsync(aPath)).StatusCode);
        var original = await Get(manager, aPath);
        Assert.Single((await Get(web, aPath)).GetProperty("items").EnumerateArray());
        var first = Assert.Single(original.GetProperty("items").EnumerateArray());
        Assert.Equal(reporterA.Id, first.GetProperty("reporterUserId").GetGuid());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("reporterPhoneNumber").ValueKind);
        Assert.Equal("Original A", first.GetProperty("description").GetString());
        Assert.Equal(2, first.GetProperty("supplements").GetArrayLength());
        var supplements = first.GetProperty("supplements").EnumerateArray().ToArray();
        Assert.Equal("Supplement 1", supplements[0].GetProperty("description").GetString());
        Assert.Equal("Supplement 2", supplements[1].GetProperty("description").GetString());
        Assert.True(supplements[0].GetProperty("receivedAt").GetDateTimeOffset() <
            supplements[1].GetProperty("receivedAt").GetDateTimeOffset());
        foreach (var supplement in supplements)
        {
            var supplementEvidence = Assert.Single(supplement.GetProperty("evidence").EnumerateArray());
            Assert.Equal(supplement.GetProperty("id").GetGuid(), supplementEvidence.GetProperty("supplementId").GetGuid());
            Assert.Equal("UNKNOWN", supplementEvidence.GetProperty("locationSource").GetString());
            Assert.Equal(JsonValueKind.Null, supplementEvidence.GetProperty("location").ValueKind);
        }
        var evidence = Assert.Single(first.GetProperty("originalEvidence").EnumerateArray());
        Assert.Equal("CAPTURE", evidence.GetProperty("locationSource").GetString());
        Assert.Equal(10.5m, evidence.GetProperty("location").GetProperty("latitude").GetDecimal());
        Assert.Equal(106.25m, evidence.GetProperty("location").GetProperty("longitude").GetDecimal());
        Assert.Equal(5m, evidence.GetProperty("location").GetProperty("accuracyMeters").GetDecimal());
        Assert.Equal(a.CapturedAt, evidence.GetProperty("capturedAt").GetDateTimeOffset());
        var contentPath = evidence.GetProperty("contentPath").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(contentPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongPm.GetAsync(contentPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.GetAsync(contentPath)).StatusCode);
        Assert.Equal(1, storage.Reads);
        await using (var db = sql.CreateDbContext())
            await db.Users.Where(u => u.Id == reporterA.Id).ExecuteUpdateAsync(u =>
                u.SetProperty(x => x.DisplayName, "Current Reporter A").SetProperty(x => x.PhoneNumber, "0901234567"));
        var current = Assert.Single((await Get(manager, aPath)).GetProperty("items").EnumerateArray());
        Assert.Equal("Current Reporter A", current.GetProperty("reporterDisplayName").GetString());
        Assert.Equal("0901234567", current.GetProperty("reporterPhoneNumber").GetString());
        var target = await manager.GetAsync($"/api/v1/cases/{a.CaseId}");
        var source = await manager.GetAsync($"/api/v1/cases/{b.CaseId}");
        using var link = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{a.CaseId}/report-links")
        {
            Content = JsonContent.Create(new
            {
                reportIds = new[] { b.ReportId },
                sourceCaseVersions = new Dictionary<Guid, string>
                { [b.CaseId] = (await source.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString()! },
                reason = "Merge details"
            })
        };
        link.Headers.Add("If-Match", target.Headers.ETag!.Tag);
        link.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, (await manager.SendAsync(link)).StatusCode);
        Assert.Equal(2, (await Get(manager, aPath)).GetProperty("items").GetArrayLength());
        var page1 = await Get(manager, aPath + "?limit=1");
        var nextCursor = page1.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        var page2 = await Get(manager, aPath + "?limit=1&cursor=" + Uri.EscapeDataString(nextCursor));
        Assert.NotEqual(Assert.Single(page1.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid(),
            Assert.Single(page2.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("nextCursor").ValueKind);
        Assert.Empty((await Get(manager, bPath)).GetProperty("items").EnumerateArray());
        var merged = await Get(manager, aPath);
        var second = Assert.Single(merged.GetProperty("items").EnumerateArray(), x => x.GetProperty("reportId").GetGuid() == b.ReportId);
        Assert.Equal(reporterB.Id, second.GetProperty("reporterUserId").GetGuid());
        Assert.Equal("Original B", second.GetProperty("description").GetString());
        Assert.Equal(JsonValueKind.Null, second.GetProperty("reporterPhoneNumber").ValueKind);
        var secondEvidence = Assert.Single(second.GetProperty("originalEvidence").EnumerateArray());
        Assert.Equal("UNKNOWN", secondEvidence.GetProperty("locationSource").GetString());
        Assert.Equal(JsonValueKind.Null, secondEvidence.GetProperty("location").ValueKind);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync(secondEvidence.GetProperty("contentPath").GetString()!
            .Replace(a.CaseId.ToString("D"), b.CaseId.ToString("D"), StringComparison.Ordinal))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(secondEvidence.GetProperty("contentPath").GetString())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync(contentPath)).StatusCode);
        var splitSource = await manager.GetAsync($"/api/v1/cases/{a.CaseId}");
        using var split = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{a.CaseId}/report-splits")
        { Content = JsonContent.Create(new { reportIds = new[] { b.ReportId }, reason = "Split details" }) };
        split.Headers.Add("If-Match", splitSource.Headers.ETag!.Tag);
        split.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        var splitResponse = await manager.SendAsync(split);
        Assert.Equal(HttpStatusCode.Created, splitResponse.StatusCode);
        var newCaseId = (await splitResponse.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync(secondEvidence.GetProperty("contentPath").GetString())).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await manager.GetAsync(secondEvidence.GetProperty("contentPath").GetString()!
            .Replace(a.CaseId.ToString("D"), newCaseId.ToString("D"), StringComparison.Ordinal))).StatusCode);
    }

    [Fact]
    public async Task PossibleMatchesUsesScopedEvidenceDistanceAndRejectsStaleCursorAfterGrouping()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var otherPm = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var crew = await User(UserRoleCode.RepairCrew);
        var project = Guid.NewGuid();
        var otherProject = Guid.NewGuid();
        await using (var db = sql.CreateDbContext())
        {
            foreach (var id in new[] { project, otherProject })
                db.Projects.Add(Project.Create(id, "MATCH-" + id.ToString("N"), "Evidence matching", null, 32648,
                    new(2026, 1, 1), new(2027, 1, 1), DateTimeOffset.UtcNow));
            db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project, pm.Id, new(2026, 1, 1)));
            db.ProjectMembers.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), otherProject, otherPm.Id, new(2026, 1, 1)));
            await db.SaveChangesAsync();
        }

        var source = await Intake(reporter.Id, true);
        var closestEvidence = Guid.NewGuid();
        var first = await Intake(reporter.Id, true, 10.5003m, closestEvidence);
        var second = await Intake(reporter.Id, true, 10.5008m);
        var far = await Intake(reporter.Id, true, 10.501m);
        var missing = await Intake(reporter.Id, false);
        var invalid = await Intake(reporter.Id, true, legacyInvalidLatitude: true);
        var foreign = await Intake(reporter.Id, true, 10.50005m);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var admin = await Client(factory, supervisor.Email!);
        using var manager = await Client(factory, pm.Email!);
        using var web = await WebCookieTestClient.Login(factory, pm.Email!);
        using var wrongManager = await Client(factory, otherPm.Email!);
        using var reporterClient = await Client(factory, reporter.Email!);
        using var crewClient = await Client(factory, crew.Email!);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        foreach (var item in new[] { source, first, second, far, missing, invalid })
            await Triage(admin, item.CaseId, project);
        await Triage(admin, foreign.CaseId, otherProject);

        var path = $"/api/v1/projects/{project}/reports/{source.ReportId}/possible-matches";
        var url = path + $"?evidenceId={source.EvidenceId}&limit=1";
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(url)).StatusCode);
        foreach (var denied in new[] { wrongManager, reporterClient, crewClient, admin })
            Assert.Equal(HttpStatusCode.Forbidden, (await denied.GetAsync(url)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync(path + $"?evidenceId={first.EvidenceId}")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync(url.Replace("limit=1", "limit=51", StringComparison.Ordinal))).StatusCode);

        var firstPage = await Get(web, url);
        Assert.Equal(100, firstPage.GetProperty("radiusMeters").GetInt32());
        Assert.Equal("report-match-v1", firstPage.GetProperty("algorithmVersion").GetString());
        Assert.Equal("GPS_AVAILABLE", firstPage.GetProperty("locationStatus").GetString());
        var row = Assert.Single(firstPage.GetProperty("items").EnumerateArray());
        Assert.Equal(first.ReportId, row.GetProperty("reportId").GetGuid());
        Assert.Equal(closestEvidence, row.GetProperty("evidenceId").GetGuid());
        Assert.Equal("POSSIBLE_SAME_INCIDENT", row.GetProperty("relationship").GetString());
        Assert.InRange(row.GetProperty("distanceMeters").GetDouble(), 10.9, 11.2);
        Assert.Equal(JsonValueKind.Null, row.GetProperty("accuracyMeters").ValueKind);
        Assert.Contains(row.GetProperty("reasonCodes").EnumerateArray(), code => code.GetString() == "ACCURACY_UNAVAILABLE");
        var next = firstPage.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(next));
        var nextUrl = url + "&cursor=" + Uri.EscapeDataString(next!);
        var secondPage = await Get(manager, nextUrl);
        var secondRow = Assert.Single(secondPage.GetProperty("items").EnumerateArray());
        Assert.Equal(second.ReportId, secondRow.GetProperty("reportId").GetGuid());
        Assert.InRange(secondRow.GetProperty("distanceMeters").GetDouble(), 88, 89);
        Assert.Equal(JsonValueKind.Null, secondPage.GetProperty("nextCursor").ValueKind);
        foreach (var item in new[] { missing, invalid })
        {
            var withoutGps = await Get(manager, $"/api/v1/projects/{project}/reports/{item.ReportId}/possible-matches?evidenceId={item.EvidenceId}");
            Assert.Equal("GPS_MISSING", withoutGps.GetProperty("locationStatus").GetString());
            Assert.Empty(withoutGps.GetProperty("items").EnumerateArray());
        }
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync(url + "&cursor=invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await manager.GetAsync(nextUrl.Replace("limit=1", "limit=2", StringComparison.Ordinal))).StatusCode);
        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(source.CaseId, (await db.Set<HuyCaseReportLink>()
                .SingleAsync(x => x.ReportId == source.ReportId && x.EndedAt == null)).CaseId);
            Assert.False(await db.Set<CaseReportLinkHistory>()
                .AnyAsync(x => x.FromCaseId == source.CaseId || x.ToCaseId == source.CaseId));
            Assert.False(await db.Defects.AnyAsync(x => x.ProjectId == project));
            Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == project));
        }

        using var target = await manager.GetAsync($"/api/v1/cases/{first.CaseId}");
        using var sourceCaseResponse = await manager.GetAsync($"/api/v1/cases/{source.CaseId}");
        target.EnsureSuccessStatusCode();
        sourceCaseResponse.EnsureSuccessStatusCode();
        var sourceCase = await sourceCaseResponse.Content.ReadFromJsonAsync<JsonElement>();
        Task<HttpResponseMessage> Group(string targetVersion, string sourceVersion)
        {
            var link = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{first.CaseId}/report-links")
            {
                Content = JsonContent.Create(new
                {
                    reportIds = new[] { source.ReportId },
                    sourceCaseVersions = new Dictionary<Guid, string> { [source.CaseId] = sourceVersion },
                    reason = "PM compared evidence"
                })
            };
            link.Headers.Add("If-Match", targetVersion);
            link.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            return manager.SendAsync(link);
        }
        var emptyVersion = Convert.ToBase64String(new byte[8]);
        var currentSourceVersion = sourceCase.GetProperty("version").GetString()!;
        using var staleTargetGroup = await Group($"\"{emptyVersion}\"", currentSourceVersion);
        using var staleSourceGroup = await Group(target.Headers.ETag!.Tag, emptyVersion);
        foreach (var conflict in new[] { staleTargetGroup, staleSourceGroup })
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, conflict.StatusCode);
            Assert.Equal("concurrency_conflict", (await conflict.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        using var grouped = await Group(target.Headers.ETag.Tag, currentSourceVersion);
        Assert.Equal(HttpStatusCode.OK, grouped.StatusCode);
        using var stale = await manager.GetAsync(nextUrl);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("candidate_stale", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var fresh = await Get(manager, url);
        Assert.Equal(first.CaseId, fresh.GetProperty("source").GetProperty("caseId").GetGuid());
        await using (var db = sql.CreateDbContext())
        {
            var links = await db.Set<HuyCaseReportLink>().Where(x => x.ReportId == source.ReportId).ToArrayAsync();
            Assert.Equal(source.CaseId, Assert.Single(links, x => x.EndedAt != null).CaseId);
            Assert.Equal(first.CaseId, Assert.Single(links, x => x.EndedAt == null).CaseId);
            Assert.True(await db.Reports.AnyAsync(x => x.Id == source.ReportId));
            var cases = await db.IncidentCases.Where(x => x.Id == source.CaseId || x.Id == first.CaseId).ToArrayAsync();
            Assert.Equal(IncidentCaseStatus.Linked, Assert.Single(cases, x => x.Id == source.CaseId).Status);
            Assert.Equal(IncidentCaseStatus.Open, Assert.Single(cases, x => x.Id == first.CaseId).Status);
            Assert.False(await db.Set<CasePublication>().AnyAsync(x => x.CaseId == source.CaseId || x.CaseId == first.CaseId));
            Assert.False(await db.Notifications.AnyAsync(x => x.SourceEntityId == source.ReportId ||
                x.SourceEntityId == source.CaseId || x.SourceEntityId == first.CaseId));
            Assert.False(await db.Defects.AnyAsync(x => x.ProjectId == project));
            Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == project));
        }
    }

    private async Task<(Guid CaseId, Guid ReportId, DateTimeOffset CapturedAt, Guid EvidenceId)> Intake(Guid owner,
        bool gps, decimal? latitude = null, Guid? closestSupplementEvidenceId = null, bool legacyInvalidLatitude = false,
        byte[]? image = null, string mediaType = "image/jpeg", IServiceProvider? storage = null)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var checksum = image is null ? new string('a', 64) : Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(image)).ToLowerInvariant();
        var size = image?.Length ?? 4;
        var file = StoredFile.Create(Guid.NewGuid(), "private/" + Guid.NewGuid().ToString("N"), mediaType == "image/png" ? "photo.png" : "photo.jpg",
            mediaType, size, checksum, owner, now, null);
        if (image is not null && storage is not null) await OwnedWebMinio.WriteVerifiedObject(storage, file.StorageUri, mediaType, image);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, owner, file.StorageUri, "REPORT_PHOTO",
            mediaType, size, checksum, 8388608, now.AddHours(24));
        db.Files.Add(file); db.FileScopes.Add(FileScope.CreatePrivate(Guid.NewGuid(), file.Id, owner, now));
        db.UploadSessions.Add(upload); await db.SaveChangesAsync();
        upload.StartUploading("fixture", now); await db.SaveChangesAsync();
        upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now); await db.SaveChangesAsync();
        upload.MarkVerified(); await db.SaveChangesAsync();
        var metadata = gps ? EvidenceCaptureMetadata.Create(now.AddMinutes(-3), EvidenceLocationSource.Capture,
            latitude ?? 10.5m, 106.25m, latitude is null ? 5m : null) : EvidenceCaptureMetadata.Create(null, EvidenceLocationSource.Unknown);
        var evidenceId = Guid.NewGuid();
        var report = Report.Create(Guid.NewGuid(), owner, gps ? "Original A" : "Original B", now,
            [VerifiedEvidenceReference.Create(evidenceId, file.Id, Convert.ToBase64String(upload.RowVersion), owner, metadata)]);
        if (gps)
            for (var i = 0; i < 2; i++)
            {
                var closest = i == 0 ? closestSupplementEvidenceId : null;
                var supplementMetadata = closest.HasValue
                    ? EvidenceCaptureMetadata.Create(now, EvidenceLocationSource.Exif, 10.5001m, 106.25m, null)
                    : null;
                report.AddSupplement(Guid.NewGuid(), $"Supplement {i + 1}",
                    [VerifiedEvidenceReference.Create(closest ?? Guid.NewGuid(), file.Id,
                        Convert.ToBase64String(upload.RowVersion), owner, supplementMetadata)], now.AddMinutes(i + 1));
            }
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        db.Reports.Add(report); db.IncidentCases.Add(incident);
        db.Set<HuyCaseReportLink>().Add(new() { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        if (legacyInvalidLatitude)
            db.Entry(report.OriginalEvidence.Single().CaptureMetadata!).Property(x => x.Latitude).CurrentValue = 91m;
        db.Entry(report).Property<long>("Revision").CurrentValue = 1;
        db.Entry(incident).Property<long>("Revision").CurrentValue = 1;
        await db.SaveChangesAsync();
        return (incident.Id, report.Id, now.AddMinutes(-3), evidenceId);
    }

    private async Task Triage(HttpClient supervisor, Guid caseId, Guid project)
    {
        var read = await supervisor.GetAsync($"/api/v1/cases/{caseId}");
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{caseId}/triage")
        { Content = JsonContent.Create(new { projectId = project, verificationMethod = "EXISTING_EVIDENCE", reason = "Detail test" }) };
        request.Headers.Add("If-Match", read.Headers.ETag!.Tag);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
        Assert.Equal(HttpStatusCode.OK, (await supervisor.SendAsync(request)).StatusCode);
    }

    private Task<RoadGuardSystem.BusinessObjects.Identity.ApplicationUser> User(UserRoleCode role) =>
        sql.CreateUserAsync("DETAIL-" + Guid.NewGuid().ToString("N"), "Current1!", role);

    private static async Task<HttpClient> Client(AuthenticationWebApplicationFactory factory, string email)
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task<JsonElement> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.True(response.Headers.CacheControl!.NoStore);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }

    private sealed class PhotoStorage : IUploadObjectStorage
    {
        private int reads;
        public int Reads => Volatile.Read(ref reads);
        public byte[] Image { get; set; } = [1, 2, 3, 4];
        public Func<Task>? OnRead { get; set; }
        public Task<string> InitiateAsync(string key, string mediaType, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string uploadId,
            IReadOnlyList<int> parts, DateTimeOffset expiresAt, CancellationToken token = default) => throw new NotSupportedException();
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken token = default) => throw new NotSupportedException();
        public async Task<Stream> OpenReadAsync(string key, CancellationToken token = default)
        {
            Interlocked.Increment(ref reads);
            if (OnRead is not null) await OnRead();
            return new MemoryStream(Image, false);
        }
    }
}
