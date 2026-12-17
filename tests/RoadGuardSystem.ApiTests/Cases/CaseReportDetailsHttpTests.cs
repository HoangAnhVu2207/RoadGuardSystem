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
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Cases;

[Collection(AuthenticationApiFixture.Name)]
public sealed class CaseReportDetailsHttpTests(AuthenticationSqlServerFixture sql)
{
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
        await using (var setup = sql.CreateDbContext())
            await setup.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-PM13-Codes.sql")));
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
        await using var codes = sql.CreateDbContext();
        var caseCode = await DisplayCodes.GetAsync(codes, "CASE", a.CaseId, default);
        var reportCode = await DisplayCodes.GetAsync(codes, "REPORT", a.ReportId, default);
        var siblingCode = await DisplayCodes.GetAsync(codes, "REPORT", b.ReportId, default);
        Assert.NotNull(caseCode);
        Assert.NotNull(reportCode);
        Assert.NotNull(siblingCode);
        Assert.NotEqual(reportCode, siblingCode);
        var routing = await supervisor.GetFromJsonAsync<JsonElement>($"/api/v1/operations/routing-inbox?search=%20{reportCode.ToLowerInvariant()}%20&limit=1");
        var routed = Assert.Single(routing.GetProperty("items").EnumerateArray());
        Assert.Equal(caseCode, routed.GetProperty("caseCode").GetString());
        Assert.Equal(reportCode, routed.GetProperty("reportCode").GetString());
        var own = await reporter.GetFromJsonAsync<JsonElement>($"/api/v1/reports?search=%20{reportCode.ToLowerInvariant()}%20&pageSize=1");
        Assert.Equal(reportCode, Assert.Single(own.GetProperty("items").EnumerateArray()).GetProperty("reportCode").GetString());
        Assert.Empty((await reporter.GetFromJsonAsync<JsonElement>($"/api/v1/reports?search={siblingCode}")).GetProperty("items").EnumerateArray());
        Assert.Equal(reportCode, (await reporter.GetFromJsonAsync<JsonElement>($"/api/v1/reports/{a.ReportId}")).GetProperty("reportCode").GetString());
        Assert.Equal(reportCode, (await reporter.GetFromJsonAsync<JsonElement>($"/api/v1/me/reports/{a.ReportId}/progress")).GetProperty("reportCode").GetString());
        var unassigned = await Get(supervisor, aPath);
        Assert.Equal(a.ReportId, Assert.Single(unassigned.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(aPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await reporter.GetAsync(aPath)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await web.GetAsync(aPath)).StatusCode);
        await AssignedCaseFixture.SeedAsync(sql, a.CaseId, project);
        await AssignedCaseFixture.SeedAsync(sql, b.CaseId, project);
        Assert.Equal(HttpStatusCode.Forbidden, (await wrongPm.GetAsync(aPath)).StatusCode);
        var original = await Get(manager, aPath);
        Assert.Single((await Get(web, aPath)).GetProperty("items").EnumerateArray());
        var first = Assert.Single(original.GetProperty("items").EnumerateArray());
        var byCode = await manager.GetFromJsonAsync<JsonElement>($"/api/v1/cases?projectId={project}&search=%20{caseCode.ToLowerInvariant()}%20&pageSize=1");
        Assert.Equal(caseCode, Assert.Single(byCode.GetProperty("items").EnumerateArray()).GetProperty("caseCode").GetString());
        Assert.Equal(caseCode, (await manager.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{a.CaseId}")).GetProperty("caseCode").GetString());
        Assert.Equal(reportCode, first.GetProperty("reportCode").GetString());
        Assert.Equal(caseCode, first.GetProperty("caseCode").GetString());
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
        var ordered = await Get(manager, aPath + "?sort=reportCodeAsc");
        Assert.True(string.CompareOrdinal(ordered.GetProperty("items")[0].GetProperty("reportCode").GetString(),
            ordered.GetProperty("items")[1].GetProperty("reportCode").GetString()) < 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync($"/api/v1/cases?projectId={project}&sort=invalid")).StatusCode);
        var byCount = await manager.GetFromJsonAsync<JsonElement>($"/api/v1/cases?projectId={project}&sort=reportCountDesc&pageSize=1");
        Assert.Equal(a.CaseId, byCount.GetProperty("items")[0].GetProperty("id").GetGuid());
        var nextCursor = page1.GetProperty("nextCursor").GetString();
        Assert.False(string.IsNullOrWhiteSpace(nextCursor));
        var page2 = await Get(manager, aPath + "?limit=1&cursor=" + Uri.EscapeDataString(nextCursor));
        Assert.NotEqual(Assert.Single(page1.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid(),
            Assert.Single(page2.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid());
        Assert.Equal(JsonValueKind.Null, page2.GetProperty("nextCursor").ValueKind);
        Assert.Empty((await Get(manager, bPath)).GetProperty("items").EnumerateArray());
        var filtered = await Get(manager, aPath + $"?search=%20{reportCode.ToLowerInvariant()}%20&limit=1");
        Assert.Equal(a.ReportId, Assert.Single(filtered.GetProperty("items").EnumerateArray()).GetProperty("reportId").GetGuid());
        Assert.Equal(JsonValueKind.Null, filtered.GetProperty("nextCursor").ValueKind);
        Assert.Equal(HttpStatusCode.BadRequest, (await manager.GetAsync(aPath + $"?search={siblingCode}&limit=1&cursor="
            + Uri.EscapeDataString(nextCursor))).StatusCode);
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
            await AssignedCaseFixture.SeedAsync(sql, item.CaseId, project);
        await AssignedCaseFixture.SeedAsync(sql, foreign.CaseId, otherProject);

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
        bool gps, decimal? latitude = null, Guid? closestSupplementEvidenceId = null, bool legacyInvalidLatitude = false)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var file = StoredFile.Create(Guid.NewGuid(), "private/" + Guid.NewGuid().ToString("N"), "photo.jpg",
            "image/jpeg", 4, new string('a', 64), owner, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, owner, file.StorageUri, "REPORT_PHOTO",
            "image/jpeg", 4, new string('a', 64), 8388608, now.AddHours(24));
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
        public int Reads { get; private set; }
        public Task<string> InitiateAsync(string key, string mediaType, CancellationToken token = default) => throw new NotSupportedException();
        public Task<IReadOnlyList<PresignedUploadPart>> PresignPartsAsync(string key, string uploadId,
            IReadOnlyList<int> parts, DateTimeOffset expiresAt, CancellationToken token = default) => throw new NotSupportedException();
        public Task<UploadObjectVerification> CompleteAndVerifyAsync(string key, string uploadId,
            IReadOnlyList<CompletedStoragePart> parts, CancellationToken token = default) => throw new NotSupportedException();
        public Task<Stream> OpenReadAsync(string key, CancellationToken token = default)
        {
            Reads++;
            return Task.FromResult<Stream>(new MemoryStream([1, 2, 3, 4], false));
        }
    }
}
