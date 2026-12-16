using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Reports;

public sealed partial class Huy01ReporterReportsApiTests
{
    [Fact]
    public async Task B4FirstPhotoPinsOneReportAndAnotherDefectNeedsANewReport()
    {
        await B4VerificationSchema.EnsureAsync(sql);
        var reporter = await sql.CreateUserAsync($"b4-first-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var sup = await sql.CreateUserAsync($"b4-pin-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage>(new VerifiedPhotoStorage());
        });
        using var owner = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await LoginAsync(owner, reporter.UserName!);
        using var supervisor = await WebCookieTestClient.Login(factory, sup.Email!);
        var a = await UploadVerifiedAsync(owner, factory);
        var b = await UploadVerifiedAsync(owner, factory);
        var c = await UploadVerifiedAsync(owner, factory);
        static object Photo((Guid FileId, string Version) file, decimal longitude, decimal? accuracy, string source = "CAPTURE")
            => new
            {
                fileId = file.FileId,
                fileVersion = file.Version,
                locationSource = source,
                capturedAt = longitude == 105 ? "2026-01-01T07:00:00Z" : "2026-01-01T07:05:00Z",
                location = source == "UNKNOWN" ? null : new { latitude = 10m, longitude, accuracyMeters = accuracy }
            };
        var key = Guid.NewGuid().ToString();
        Task<HttpResponseMessage> Create(string id, params object[] evidence)
            => SendAsync(owner, HttpMethod.Post, "/api/v1/reports", new { description = "One defect", evidence }, id);
        var extra = Photo(b, 106, 5);
        foreach (var invalid in new[] { Photo(a, 105, null), Photo(a, 105, 60.0001m), Photo(a, 105, 1, "MANUAL"),
                     Photo(a, 105, 1, "EXIF"), Photo(a, 105, null, "UNKNOWN") })
        {
            using var rejected = await Create(key, invalid, extra);
            Assert.Equal(HttpStatusCode.BadRequest, rejected.StatusCode);
            Assert.Equal("validation_error", (await rejected.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        }
        var first = Photo(a, 105, 60);
        using var created = await Create(key, first, extra);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var body = await created.Content.ReadFromJsonAsync<JsonElement>();
        var r17 = body.GetProperty("id").GetGuid();
        Assert.Equal(2, body.GetProperty("evidenceIds").GetArrayLength());
        using var retry = await Create(key, first, extra);
        Assert.Equal(r17, (await retry.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        Assert.Equal(HttpStatusCode.Conflict, (await Create(key, extra, first)).StatusCode);
        using var next = await Create(Guid.NewGuid().ToString(), Photo(c, 106, 0));
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        Assert.NotEqual(r17, (await next.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        await using var db = sql.CreateDbContext();
        Assert.Equal(2, await db.Reports.CountAsync(r => r.ReporterUserId == reporter.Id));
        var caseId = await db.Set<HuyCaseReportLink>().Where(l => l.ReportId == r17).Select(l => l.CaseId).SingleAsync();
        var path = $"/api/v1/cases/{caseId}/routing?reportId={r17}";
        async Task CheckPin()
        {
            var assessment = await supervisor.GetFromJsonAsync<JsonElement>(path);
            Assert.Equal(body.GetProperty("evidenceIds")[0].GetGuid(), assessment.GetProperty("sourceId").GetGuid());
            Assert.Equal(105m, assessment.GetProperty("point").GetProperty("longitude").GetDecimal());
            Assert.Equal(60m, assessment.GetProperty("point").GetProperty("accuracyMeters").GetDecimal());
        }
        await CheckPin();
        using var extraOnly = await SendAsync(owner, HttpMethod.Post, $"/api/v1/reports/{r17}/supplements",
            new { description = "Another view", evidence = new[] { Photo(await UploadVerifiedAsync(owner, factory), 106, 5) } },
            Guid.NewGuid().ToString(), created.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, extraOnly.StatusCode);
        await CheckPin();
        var originalId = body.GetProperty("evidenceIds")[0].GetGuid();
        var own = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/reports/{r17}");
        var photos = own.GetProperty("evidence").EnumerateArray().ToArray();
        Assert.Equal(3, photos.Length);
        Assert.Equal(originalId, photos[0].GetProperty("id").GetGuid());
        Assert.Single(photos, e => e.TryGetProperty("location", out _));
        var inbox = await B4RoutingInbox.ReadAllAsync(supervisor);
        var row = Assert.Single(inbox, i => i.GetProperty("reportId").GetGuid() == r17);
        Assert.Equal(105m, row.GetProperty("point").GetProperty("longitude").GetDecimal());
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "One pin", null, 32648, null, null, now);
        var road = RoadSection.Create(Guid.NewGuid(), project.Id, "R1");
        var section = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
            new LineString([new Coordinate(499000, 1105412), new Coordinate(501000, 1105412)]) { SRID = 32648 }, now, "Road");
        db.AddRange(project, road, section);
        await db.SaveChangesAsync();
        using var current = await supervisor.GetAsync(path);
        var version = (await current.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("evaluationVersion").GetString();
        using var assigned = await SendAsync(supervisor, HttpMethod.Post, $"/api/v1/cases/{caseId}/route",
            new { reportId = r17, projectId = project.Id, routeId = section.Id, evaluationVersion = version },
            Guid.NewGuid().ToString(), current.Headers.ETag!.Tag);
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        var point = await db.Set<ReporterVerificationPoint>().SingleAsync(p => p.ReportId == r17);
        Assert.Equal(originalId, point.EvidenceId);
        Assert.Equal(105m, point.Longitude);
    }

    [Fact]
    public async Task B4SupplementRequestIsPrivateAndOnlyFreshEvidenceCanCloseTheCurrentRequest()
    {
        await ReporterSupplementSchema.EnsureAsync(sql);
        var reporter = await sql.CreateUserAsync($"b4-owner-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var other = await sql.CreateUserAsync($"b4-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var sup = await sql.CreateUserAsync($"b4-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage>(new VerifiedPhotoStorage());
        });
        using var owner = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var stranger = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await LoginAsync(owner, reporter.UserName!);
        await LoginAsync(stranger, other.UserName!);
        using var supervisor = await WebCookieTestClient.Login(factory, sup.Email!);
        var first = await UploadVerifiedAsync(owner, factory);
        var second = await UploadVerifiedAsync(owner, factory);
        var foreign = await UploadVerifiedAsync(stranger, factory);
        static object Photo((Guid FileId, string Version) file, decimal longitude) => new
        {
            description = "Road position",
            evidence = new[] { new { fileId = file.FileId, fileVersion = file.Version, locationSource = "CAPTURE",
                location = new { latitude = 10m, longitude, accuracyMeters = 5m } } }
        };
        using var created = await SendAsync(owner, HttpMethod.Post, "/api/v1/reports", Photo(first, 106), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var reportId = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var db = sql.CreateDbContext();
        var caseId = await db.Set<HuyCaseReportLink>().Where(l => l.ReportId == reportId && l.EndedAt == null).Select(l => l.CaseId).SingleAsync();
        using var sibling = await SendAsync(stranger, HttpMethod.Post, "/api/v1/reports", Photo(foreign, 105), Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, sibling.StatusCode);
        var siblingId = (await sibling.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await JoinSupplementFixtureAsync(caseId, reportId, siblingId);
        var project = Project.Create(Guid.NewGuid(), "MAP-" + Guid.NewGuid().ToString("N"), "Supplement test", null, 32648, null, null, DateTimeOffset.UtcNow);
        var section = RoadSection.Create(Guid.NewGuid(), project.Id, "R1", "Supplement route");
        var shape = new LineString([new Coordinate(499000, 1105412.4913010783), new Coordinate(501000, 1105412.4913010783)]) { SRID = 32648 };
        var route = RoadSectionVersion.Create(Guid.NewGuid(), section.Id, 1, true, shape, DateTimeOffset.UtcNow, "Reference geometry");
        db.AddRange(project, section, route);
        await db.SaveChangesAsync();
        async Task<bool> InInbox()
            => (await B4RoutingInbox.ReadAllAsync(supervisor)).Any(r => r.GetProperty("reportId").GetGuid() == reportId);
        Assert.True(await InInbox());
        var routing = $"/api/v1/cases/{caseId}/routing?reportId={reportId}";
        var requestPath = $"/api/v1/cases/{caseId}/supplement-requests";
        var detailPath = $"/api/v1/reports/{reportId}";
        var progressPath = $"/api/v1/me/reports/{reportId}/progress";
        using var initial = await supervisor.GetAsync(routing);
        Assert.Equal(HttpStatusCode.OK, initial.StatusCode);
        var previous = await initial.Content.ReadFromJsonAsync<JsonElement>();
        var before = initial.Headers.ETag!.Tag;
        var body = new { reportId, reasonCode = "OUTSIDE_ROUTE", message = "Chụp lại đúng vị trí" };
        var key = Guid.NewGuid().ToString();
        Task<HttpResponseMessage> Ask(object payload, string tag, string requestKey)
            => SendAsync(supervisor, HttpMethod.Post, requestPath, payload, requestKey, tag);
        supervisor.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.Forbidden, (await Ask(body, before, key)).StatusCode);
        await WebCookieTestClient.RefreshCsrf(supervisor);
        Assert.Equal(HttpStatusCode.PreconditionRequired, (await SendAsync(supervisor, HttpMethod.Post, requestPath, body, key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(body, before, "invalid")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(body, "W/" + before, key)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Ask(new { reportId, body.reasonCode, body.message, extra = "untrusted" }, before, key)).StatusCode);
        using var noReason = await Ask(body with { reasonCode = " " }, before, key);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, noReason.StatusCode);
        Assert.Equal("reason_required", (await noReason.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await Ask(body with { message = " " }, before, key)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Ask(body with { reportId = Guid.NewGuid() }, before, key)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await SendAsync(owner, HttpMethod.Post, requestPath, body, key, before)).StatusCode);

        var asks = await Task.WhenAll(Ask(body, before, key), Ask(body, before, key));
        Assert.All(asks, response => Assert.Equal(HttpStatusCode.Created, response.StatusCode));
        Assert.Equal(await asks[0].Content.ReadAsStringAsync(), await asks[1].Content.ReadAsStringAsync());
        var pending = await asks[0].Content.ReadFromJsonAsync<JsonElement>();
        var requestId = pending.GetProperty("requestId").GetGuid();
        Assert.Equal(reportId, pending.GetProperty("reportId").GetGuid());
        Assert.Equal("WAITING_REPORTER", pending.GetProperty("state").GetString());
        var pendingTag = asks[0].Headers.ETag!.Tag;
        Assert.NotEqual(before, pendingTag);
        using var changed = await Ask(body with { message = "Changed" }, before, key);
        Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
        Assert.Equal("idempotency_conflict", (await changed.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Ask(body, before, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Ask(body, pendingTag, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(IncidentCaseStatus.Unassigned, await db.IncidentCases.Where(c => c.Id == caseId).Select(c => c.Status).SingleAsync());
        var notice = await db.Notifications.SingleAsync(n => n.SourceEntityId == requestId);
        Assert.Equal(reporter.Id, notice.RecipientUserId);
        Assert.Equal(1, await db.OutboxMessages.CountAsync(m => m.Id == requestId && m.MessageType == "report.supplement_requested.v1"));
        var noticePath = $"/api/v1/notifications/{notice.Id}";
        using var noticeDetail = await owner.GetAsync(noticePath);
        Assert.Equal(HttpStatusCode.OK, noticeDetail.StatusCode);
        Assert.Equal(reportId, (await noticeDetail.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resourceId").GetGuid());
        var notices = await owner.GetFromJsonAsync<JsonElement>("/api/v1/notifications");
        Assert.Equal(reportId, Assert.Single(notices.GetProperty("items").EnumerateArray()).GetProperty("resourceId").GetGuid());
        using var read = new HttpRequestMessage(HttpMethod.Post, noticePath + "/read");
        read.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        read.Headers.TryAddWithoutValidation("If-Match", noticeDetail.Headers.ETag!.Tag);
        using var marked = await owner.SendAsync(read);
        Assert.Equal(HttpStatusCode.OK, marked.StatusCode);
        Assert.Equal(reportId, (await marked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("resourceId").GetGuid());
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync($"/api/v1/notifications/{notice.Id}")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await stranger.GetAsync(progressPath)).StatusCode);
        var siblingProgress = await stranger.GetFromJsonAsync<JsonElement>($"/api/v1/me/reports/{siblingId}/progress");
        Assert.Equal(JsonValueKind.Null, siblingProgress.GetProperty("supplementRequest").ValueKind);
        Assert.Empty((await stranger.GetFromJsonAsync<JsonElement>("/api/v1/notifications")).GetProperty("items").EnumerateArray());
        using var supervisorBearer = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await LoginAsync(supervisorBearer, sup.UserName!);
        Assert.Equal(HttpStatusCode.Forbidden, (await supervisorBearer.GetAsync(progressPath)).StatusCode);
        var progress = await owner.GetFromJsonAsync<JsonElement>(progressPath);
        Assert.Equal(requestId, progress.GetProperty("supplementRequest").GetProperty("requestId").GetGuid());
        Assert.Equal(body.message, progress.GetProperty("supplementRequest").GetProperty("message").GetString());
        Assert.Equal(body.reasonCode, progress.GetProperty("supplementRequest").GetProperty("reasonCode").GetString());
        Assert.False(progress.GetProperty("complete").GetBoolean());
        Assert.Empty(progress.GetProperty("items").EnumerateArray());
        using var detail = await owner.GetAsync(detailPath);
        var tag = detail.Headers.ETag!.Tag;
        Assert.NotEqual(created.Headers.ETag!.Tag, tag);
        var submitKey = Guid.NewGuid().ToString();
        Task<HttpResponseMessage> Submit(object payload, string etag, string idempotencyKey)
            => SendAsync(owner, HttpMethod.Post, detailPath + "/supplements", payload, idempotencyKey, etag);
        using var missingGps = await Submit(new
        {
            description = "Missing GPS",
            evidence = new[] {
            new { fileId = second.FileId, fileVersion = second.Version, locationSource = "UNKNOWN" } }
        }, tag, submitKey);
        Assert.Equal(HttpStatusCode.BadRequest, missingGps.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await Submit(Photo(foreign, 105), tag, submitKey)).StatusCode);
        Assert.Equal(HttpStatusCode.Conflict, (await Submit(Photo(first, 105), tag, submitKey)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Submit(Photo(second, 105), created.Headers.ETag.Tag, submitKey)).StatusCode);
        Assert.Equal(tag, (await owner.GetAsync(detailPath)).Headers.ETag!.Tag);
        Assert.False(await InInbox());
        using var pendingAssessment = await supervisor.GetAsync(routing);
        Assert.Equal(pendingTag, pendingAssessment.Headers.ETag!.Tag);
        var evaluation = (await pendingAssessment.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("evaluationVersion").GetString();
        Task<HttpResponseMessage> Assign() => SendAsync(supervisor, HttpMethod.Post, $"/api/v1/cases/{caseId}/route",
            new { reportId, projectId = project.Id, routeId = route.Id, evaluationVersion = evaluation }, Guid.NewGuid().ToString(), pendingTag);
        using var blocked = await Assign();
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.Equal("supplement_pending", (await blocked.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        var race = await Task.WhenAll(Submit(Photo(second, 105), tag, submitKey), Submit(Photo(second, 105), tag, submitKey), Assign());
        Assert.True(race[2].StatusCode is HttpStatusCode.Conflict or HttpStatusCode.PreconditionFailed);
        var submits = race[..2];
        Assert.All(submits, response => Assert.Equal(HttpStatusCode.OK, response.StatusCode));
        Assert.Equal(await submits[0].Content.ReadAsStringAsync(), await submits[1].Content.ReadAsStringAsync());
        var updated = await submits[0].Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(reportId, updated.GetProperty("id").GetGuid());
        Assert.Equal(2, updated.GetProperty("evidence").GetArrayLength());
        Assert.Equal(first.FileId, updated.GetProperty("evidence")[0].GetProperty("fileId").GetGuid());
        Assert.Equal(second.FileId, updated.GetProperty("evidence")[1].GetProperty("fileId").GetGuid());
        Assert.Equal(updated.GetProperty("supplements")[0].GetProperty("id").GetGuid(),
            updated.GetProperty("evidence")[1].GetProperty("supplementId").GetGuid());
        Assert.Equal(JsonValueKind.Null, (await owner.GetFromJsonAsync<JsonElement>(progressPath)).GetProperty("supplementRequest").ValueKind);
        Assert.True(await InInbox());
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Assign()).StatusCode);
        using var assessed = await supervisor.GetAsync(routing);
        var fresh = await assessed.Content.ReadFromJsonAsync<JsonElement>();
        Assert.NotEqual(pendingTag, assessed.Headers.ETag!.Tag);
        Assert.NotEqual(previous.GetProperty("evaluationVersion").GetString(), fresh.GetProperty("evaluationVersion").GetString());
        Assert.Equal(105m, fresh.GetProperty("point").GetProperty("longitude").GetDecimal());
        using var next = await Ask(body, assessed.Headers.ETag.Tag, Guid.NewGuid().ToString());
        Assert.Equal(HttpStatusCode.Created, next.StatusCode);
        var nextId = (await next.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestId").GetGuid();
        Assert.NotEqual(requestId, nextId);
        Assert.Equal(HttpStatusCode.OK, (await Submit(Photo(second, 105), tag, submitKey)).StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await Submit(Photo(second, 105), submits[0].Headers.ETag!.Tag, Guid.NewGuid().ToString())).StatusCode);
        Assert.Equal(nextId, (await owner.GetFromJsonAsync<JsonElement>(progressPath)).GetProperty("supplementRequest").GetProperty("requestId").GetGuid());
        var fulfilled = await db.Set<ReporterSupplementRequest>().SingleAsync(r => r.Id == requestId);
        Assert.Equal(updated.GetProperty("supplements")[0].GetProperty("id").GetGuid(), fulfilled.SupplementId);
        Assert.NotNull(fulfilled.FulfilledAt);
        Assert.Equal(nextId, await db.Set<ReporterSupplementRequest>().Where(r => r.ReportId == reportId && r.FulfilledAt == null).Select(r => r.Id).SingleAsync());
        Assert.Equal(1, await db.Reports.CountAsync(r => r.ReporterUserId == reporter.Id));
        Assert.Equal(1, await db.ReportSupplements.CountAsync(s => s.ReportId == reportId));
    }

    [Fact]
    public async Task B4LateSupplementCannotInvalidateAnAssignedPoint()
    {
        await B4VerificationSchema.EnsureAsync(sql);
        var reporter = await sql.CreateUserAsync($"b4-late-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage>(new VerifiedPhotoStorage());
        });
        using var owner = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await LoginAsync(owner, reporter.UserName!);
        static object Photo((Guid FileId, string Version) file) => new
        {
            description = "Road position",
            evidence = new[] { new { fileId = file.FileId, fileVersion = file.Version, locationSource = "CAPTURE",
                location = new { latitude = 10m, longitude = 105m, accuracyMeters = 5m } } }
        };
        using var created = await SendAsync(owner, HttpMethod.Post, "/api/v1/reports", Photo(await UploadVerifiedAsync(owner, factory)), Guid.NewGuid().ToString());
        var id = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        await using var db = sql.CreateDbContext();
        var report = await db.Reports.Include(r => r.OriginalEvidence).SingleAsync(r => r.Id == id);
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == db.Set<HuyCaseReportLink>().Where(l => l.ReportId == id).Select(l => l.CaseId).Single());
        var now = DateTimeOffset.UtcNow;
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Late test", null, 32648, null, null, now);
        var road = RoadSection.Create(Guid.NewGuid(), project.Id, "R1");
        var section = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
            new LineString([new Coordinate(499000, 1105412), new Coordinate(501000, 1105412)]) { SRID = 32648 }, now, "Road");
        incident.AssignProject(project.Id, "Routed", now);
        db.Entry(incident).Property<long>("Revision").CurrentValue++;
        db.AddRange(project, road, section);
        await db.SaveChangesAsync();
        db.Add(new ReporterVerificationPoint
        {
            Id = Guid.NewGuid(),
            ProjectId = project.Id,
            ReportId = id,
            CaseId = incident.Id,
            RoadSectionVersionId = section.Id,
            EvidenceId = report.OriginalEvidence[0].Id,
            ReportVersion = created.Headers.ETag!.Tag.Trim('"'),
            Latitude = 10,
            Longitude = 105,
            AccuracyMeters = 5,
            CreatedAt = now
        });
        await db.SaveChangesAsync();
        using var late = await SendAsync(owner, HttpMethod.Post, $"/api/v1/reports/{id}/supplements",
            Photo(await UploadVerifiedAsync(owner, factory)), Guid.NewGuid().ToString(), created.Headers.ETag.Tag);
        Assert.Equal(HttpStatusCode.Conflict, late.StatusCode);
        Assert.False(await db.ReportSupplements.AnyAsync(s => s.ReportId == id));
    }

    private async Task JoinSupplementFixtureAsync(Guid caseId, Guid reportId, Guid siblingId)
    {
        // Reproduce an existing multi-reporter Case without granting a merge command.
        await using var db = sql.CreateDbContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var sibling = db.Set<HuyCaseReportLink>().Where(l => l.ReportId == siblingId && l.EndedAt == null);
        var previousCase = await sibling.Select(l => l.CaseId).SingleAsync();
        var active = JsonSerializer.Serialize(new[] { reportId, siblingId });
        var none = "[]";
        var now = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [IncidentCases] SET [ActiveReportIdsJson]={active},[Revision]=[Revision]+1 WHERE [Id]={caseId}");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE [IncidentCases] SET [ActiveReportIdsJson]={none},[Status]={(byte)IncidentCaseStatus.Linked},[LinkedTargetCaseId]={caseId},[Revision]=[Revision]+1 WHERE [Id]={previousCase}");
        await sibling.ExecuteUpdateAsync(l => l.SetProperty(x => x.EndedAt, now));
        db.Add(new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = caseId, ReportId = siblingId, StartedAt = now });
        await db.SaveChangesAsync();
        await transaction.CommitAsync();
    }
}
