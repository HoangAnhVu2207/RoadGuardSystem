using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Models.Huy01;
using Xunit;

namespace RoadGuardSystem.ApiTests.Cases;

[Collection(AuthenticationApiFixture.Name)]
public sealed class ReporterRoutingMapHttpTests(AuthenticationSqlServerFixture sql) : IDisposable
{
    private readonly InMemoryLogProvider _logs = new();
    public void Dispose() => _logs.Dispose();
    private AuthenticationWebApplicationFactory Factory() => new(sql.ConnectionString,
        configureTestServices: services => services.AddSingleton<ILoggerProvider>(_logs));
    [Fact]
    public async Task RoutingSwaggerHasTypedContractsCookieAlternativesAndConditionalHeaders()
    {
        await using var factory = new CustomWebApplicationFactory("Development");
        using var client = factory.CreateClient();
        var response = await client.GetAsync("/swagger/v1/swagger.json");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var document = await response.Content.ReadFromJsonAsync<JsonElement>();
        foreach (var (path, method) in new[] { ("/api/v1/company/road-map", "get"), ("/api/v1/cases/{caseId}/routing-candidates", "get"),
                     ("/api/v1/cases/{caseId}/routing-decisions", "get"), ("/api/v1/cases/{caseId}/routing-decisions", "post"),
                     ("/api/v1/cases/{caseId}/routing", "get"), ("/api/v1/cases/{caseId}/route", "post") })
        {
            var operation = document.GetProperty("paths").GetProperty(path).GetProperty(method);
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), s => s.TryGetProperty("Bearer", out _));
            Assert.Contains(operation.GetProperty("security").EnumerateArray(), s => s.TryGetProperty("WebSession", out _) &&
                (method == "get" ? !s.TryGetProperty("CsrfToken", out _) : s.TryGetProperty("CsrfToken", out _)));
            Assert.True(operation.GetProperty("responses").GetProperty("200").GetProperty("content").GetProperty("application/json").GetProperty("schema").TryGetProperty("$ref", out _));
        }
        var mapOperation = document.GetProperty("paths").GetProperty("/api/v1/company/road-map").GetProperty("get");
        Assert.Contains(mapOperation.GetProperty("parameters").EnumerateArray(), p => p.GetProperty("name").GetString() == "If-None-Match");
        Assert.True(mapOperation.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        var decisionOperation = document.GetProperty("paths").GetProperty("/api/v1/cases/{caseId}/routing-decisions").GetProperty("post");
        Assert.True(decisionOperation.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        var assessment = document.GetProperty("paths").GetProperty("/api/v1/cases/{caseId}/routing").GetProperty("get");
        Assert.True(assessment.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        var assignment = document.GetProperty("paths").GetProperty("/api/v1/cases/{caseId}/route").GetProperty("post");
        Assert.True(assignment.GetProperty("responses").GetProperty("200").GetProperty("headers").TryGetProperty("ETag", out _));
        Assert.Contains(assignment.GetProperty("parameters").EnumerateArray(), IsRequiredHeader("If-Match"));
        Assert.Contains(assignment.GetProperty("parameters").EnumerateArray(), IsRequiredHeader("Idempotency-Key"));
        var schemas = document.GetProperty("components").GetProperty("schemas");
        Assert.Equal(100, schemas.GetProperty("RoutingWholeCaseAttestation").GetProperty("properties").GetProperty("reports").GetProperty("maxItems").GetInt32());
        Assert.Equal(20, schemas.GetProperty("RoutingReportAttestation").GetProperty("properties").GetProperty("sourceReferences").GetProperty("maxItems").GetInt32());
        var output = Environment.GetEnvironmentVariable("ROADGUARD_ROUTING_OPENAPI_OUTPUT");
        if (!string.IsNullOrWhiteSpace(output)) await File.WriteAllTextAsync(output, document.GetRawText());

        static Predicate<JsonElement> IsRequiredHeader(string name) => parameter =>
            parameter.GetProperty("name").GetString() == name && parameter.GetProperty("in").GetString() == "header" &&
            parameter.GetProperty("required").GetBoolean();
    }

    [Fact]
    public async Task MapUsesRealGeometryIntersectionStablePagesAndCurrentSupervisorAuthority()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var first = await Route(32648, false);
        var second = await Route(32649, true);
        var unsupported = await Route(32648, false, native: true);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var seen = new HashSet<Guid>();
        string? next = null;
        do
        {
            var page = await Get(client, "/api/v1/company/road-map?limit=20" + (next is null ? "" : "&cursor=" + Uri.EscapeDataString(next)));
            foreach (var feature in page.GetProperty("features").EnumerateArray()) Assert.True(seen.Add(feature.GetProperty("id").GetGuid()));
            next = page.GetProperty("nextCursor").GetString();
        } while (next is not null);
        Assert.Contains(first.RouteId, seen); Assert.Contains(second.RouteId, seen); Assert.DoesNotContain(unsupported.RouteId, seen);
        // Both endpoints lie outside this thin box; the actual line crosses it.
        var intersectingFeatures = new List<JsonElement>();
        var unavailableRoutes = new List<JsonElement>();
        next = null;
        do
        {
            var intersect = await Get(client, "/api/v1/company/road-map?bbox=104.9999,9.9999,105.0001,10.0001" +
                (next is null ? "" : "&cursor=" + Uri.EscapeDataString(next)));
            intersectingFeatures.AddRange(intersect.GetProperty("features").EnumerateArray().Select(f => f.Clone()));
            unavailableRoutes.AddRange(intersect.GetProperty("unavailableRoutes").EnumerateArray().Select(r => r.Clone()));
            next = intersect.GetProperty("nextCursor").GetString();
        } while (next is not null);
        var featureA = Assert.Single(intersectingFeatures, f => f.GetProperty("id").GetGuid() == first.RouteId);
        var xy = featureA.GetProperty("geometry").GetProperty("coordinates")[0];
        Assert.InRange(xy[0].GetDouble(), 104.98, 105); Assert.InRange(xy[1].GetDouble(), 9.99999, 10.00001);
        Assert.Contains(unavailableRoutes, r => r.GetProperty("routeVersionId").GetGuid() == unsupported.RouteId);
        using var response = await client.GetAsync("/api/v1/company/road-map?limit=1");
        var tag = response.Headers.ETag!.Tag;
        var one = await response.Content.ReadFromJsonAsync<JsonElement>();
        var cursor = one.GetProperty("nextCursor").GetString()!;
        using var cached = new HttpRequestMessage(HttpMethod.Get, "/api/v1/company/road-map?limit=1");
        cached.Headers.TryAddWithoutValidation("If-None-Match", tag);
        Assert.Equal(HttpStatusCode.NotModified, (await client.SendAsync(cached)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/company/road-map?limit=2&cursor=" + Uri.EscapeDataString(cursor))).StatusCode);
        using var manager = await WebCookieTestClient.Login(factory, pm.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync("/api/v1/company/road-map")).StatusCode);
        var otherSupervisor = await User(UserRoleCode.Supervisor);
        using var otherReader = await WebCookieTestClient.Login(factory, otherSupervisor.Email!);
        Assert.Equal(HttpStatusCode.BadRequest, (await otherReader.GetAsync("/api/v1/company/road-map?limit=1&cursor=" + Uri.EscapeDataString(cursor))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/company/road-map?bbox=105,10,104,11")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await client.GetAsync("/api/v1/company/road-map?limit=101")).StatusCode);
        await Route(32648, false);
        Assert.Equal(HttpStatusCode.Conflict, (await client.GetAsync("/api/v1/company/road-map?limit=1&cursor=" + Uri.EscapeDataString(cursor))).StatusCode);
        await using (var db = sql.CreateDbContext())
            await db.Users.Where(u => u.Id == sup.Id).ExecuteUpdateAsync(u => u.SetProperty(x => x.Status, UserStatus.Suspended));
        using var revoked = new HttpRequestMessage(HttpMethod.Get, "/api/v1/company/road-map?limit=1");
        revoked.Headers.TryAddWithoutValidation("If-None-Match", tag);
        Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(revoked)).StatusCode);
    }

    [Fact]
    public async Task CandidatesPinTheSelectedEvidenceAndKeepDistanceSeparateFromResponsibility()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id);
        var route = await Route(32648, false);
        await using var factory = Factory();
        using var client = await Bearer(factory, sup.Email!);
        var a = await Get(client, CandidatePath(source, source.EvidenceA));
        var b = await Get(client, CandidatePath(source, source.EvidenceB));
        Assert.Equal(105m, a.GetProperty("source").GetProperty("longitude").GetDecimal());
        Assert.Equal(106m, b.GetProperty("source").GetProperty("longitude").GetDecimal());
        Assert.NotEqual(a.GetProperty("evaluationVersion").GetString(), b.GetProperty("evaluationVersion").GetString());
        var candidate = await Candidate(client, source, source.EvidenceA, route.RouteId);
        Assert.InRange(candidate.GetProperty("distanceMeters").GetDouble(), 0, .01);
        Assert.Equal("UNKNOWN", candidate.GetProperty("spatialRelation").GetString());
        Assert.Equal("UNKNOWN", candidate.GetProperty("responsibility").GetString());
        Assert.Equal("CLIENT_CLAIMED", a.GetProperty("source").GetProperty("captureTimeProvenance").GetString());
        Assert.Equal(JsonValueKind.Null, a.GetProperty("source").GetProperty("accuracyMeters").ValueKind);
        var missing = await Get(client, CandidatePath(source, source.MissingEvidence));
        Assert.Empty(missing.GetProperty("candidates").EnumerateArray());
        Assert.Contains("GPS_MISSING", missing.GetProperty("missingReasons").EnumerateArray().Select(x => x.GetString()));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(CandidatePath(source, Guid.NewGuid()))).StatusCode);
        using var owner = await Bearer(factory, reporter.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await owner.GetAsync(CandidatePath(source, source.EvidenceA))).StatusCode);
        await using (var db = sql.CreateDbContext())
            await db.UploadSessions.Where(u => u.FileId == source.FileA).ExecuteUpdateAsync(u => u.SetProperty(x => x.StorageUploadId, "source-version-changed"));
        Assert.Equal(HttpStatusCode.PreconditionFailed, (await client.GetAsync(CandidatePath(source, source.EvidenceA))).StatusCode);
    }

    [Theory]
    [InlineData(0, 60.0, true, true, null)]
    [InlineData(59.9, 20.0, true, true, null)]
    [InlineData(60.01, 20.0, true, false, "route_outside")]
    [InlineData(61, 20.0, true, false, "route_outside")]
    [InlineData(0, 61.0, true, false, "gps_invalid")]
    [InlineData(0, null, true, false, "gps_invalid")]
    [InlineData(-1, 20.0, false, false, "route_outside")]
    public async Task B4RoutingRechecksGpsAndEndCutsBeforeAssigningWithoutAMethod(
        double offset, double? accuracy, bool insideEnds, bool eligible, string? error)
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id, (decimal?)accuracy);
        // The report is on the UTM central meridian. Northing is its independently
        // known grid value at latitude 10. Offset along longitude for the endpoint case.
        const double y = 1105412.4913010783;
        var groundOffset = offset * 0.99432;
        var shape = offset < 0
            ? new LineString([new Coordinate(500000 - offset, y), new Coordinate(501000, y)])
            : new LineString([new Coordinate(499000, y + groundOffset), new Coordinate(501000, y + groundOffset)]);
        var route = await Route(32648, false, testShape: shape);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var assessment = await Get(client, $"/api/v1/cases/{source.CaseId}/routing?reportId={source.ReportId}");
        var candidate = Assert.Single(assessment.GetProperty("candidates").EnumerateArray(),
            c => c.GetProperty("routeId").GetGuid() == route.RouteId);
        Assert.Equal(insideEnds, candidate.GetProperty("insideEnds").GetBoolean());
        Assert.Equal(eligible, candidate.GetProperty("eligible").GetBoolean());
        var body = new
        {
            reportId = source.ReportId,
            projectId = route.ProjectId,
            routeId = route.RouteId,
            evaluationVersion = assessment.GetProperty("evaluationVersion").GetString()
        };
        var version = assessment.GetProperty("version").GetString()!;
        using var stale = await Write(client, source.CaseId, "route", version, Guid.NewGuid().ToString(),
            body with { evaluationVersion = "old" });
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var key = Guid.NewGuid().ToString();
        using var response = await Write(client, source.CaseId, "route", version, key, body);
        var result = await response.Content.ReadFromJsonAsync<JsonElement>();
        await using var db = sql.CreateDbContext();
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == source.CaseId);
        if (error is not null)
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Equal(error, result.GetProperty("code").GetString());
            Assert.Null(incident.ProjectId);
            Assert.False(await db.Set<CaseRoutingEvent>().AnyAsync(x => x.CaseId == source.CaseId));
            return;
        }
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("ROUTED", result.GetProperty("state").GetString());
        Assert.Equal(route.ProjectId, incident.ProjectId);
        Assert.Null(incident.VerificationMethod);
        using var replay = await Write(client, source.CaseId, "route", version, key, body);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(await response.Content.ReadAsStringAsync(), await replay.Content.ReadAsStringAsync());
        var routingEvent = await db.Set<CaseRoutingEvent>().SingleAsync(x => x.CaseId == source.CaseId);
        Assert.Equal(source.ReportId, routingEvent.ReportId);
        Assert.Equal(source.EvidenceA, routingEvent.EvidenceId);
        Assert.Equal(route.RouteId, JsonDocument.Parse(routingEvent.TriageSourceJson!).RootElement.GetProperty("routeVersionId").GetGuid());
    }

    [Fact]
    public async Task B4VerificationInboxUsesOneStablePointPerReportedLocationAndGroupsTheEntireCase()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var owner = await User(UserRoleCode.Reporter);
        var one = await Intake(owner.Id, 10m);
        var two = await Intake(owner.Id, 20m);
        await JoinUnassigned(one, two);
        var route = await Route(32648, false, pm: manager.Id);
        await using var factory = Factory();
        using var sup = await Bearer(factory, supervisor.Email!);
        using var pm = await Bearer(factory, manager.Email!);
        await using (var setup = sql.CreateDbContext())
            await setup.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-PM13-Codes.sql")));
        var assessed = await Get(sup, $"/api/v1/cases/{one.CaseId}/routing?reportId={one.ReportId}");
        using var routed = await Write(sup, one.CaseId, "route", assessed.GetProperty("version").GetString()!,
            Guid.NewGuid().ToString(), new
            {
                one.ReportId,
                route.ProjectId,
                route.RouteId,
                EvaluationVersion = assessed.GetProperty("evaluationVersion").GetString()
            });
        Assert.Equal(HttpStatusCode.OK, routed.StatusCode);
        var path = $"/api/v1/projects/{route.ProjectId}/verification-inbox";
        var page = await Get(pm, path + "?limit=1");
        var first = Assert.Single(page.GetProperty("items").EnumerateArray());
        var second = Assert.Single((await Get(pm, path + "?limit=1&cursor=" +
            Uri.EscapeDataString(page.GetProperty("nextCursor").GetString()!))).GetProperty("items").EnumerateArray());
        Assert.NotEqual(first.GetProperty("pointId").GetGuid(), second.GetProperty("pointId").GetGuid());
        Assert.NotEqual(first.GetProperty("reportId").GetGuid(), second.GetProperty("reportId").GetGuid());
        Assert.False(first.GetProperty("ready").GetBoolean());
        Assert.DoesNotContain(first.GetProperty("pointId").GetGuid(), new[] { one.EvidenceA, one.EvidenceB, two.EvidenceA, two.EvidenceB });
        Assert.Equal(first.GetProperty("pointId").GetGuid(), (await Get(pm, path)).GetProperty("items")[0].GetProperty("pointId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.GetAsync(path)).StatusCode);
        var verification = $"/api/v1/cases/{one.CaseId}/verification";
        var body = await Get(pm, verification);
        Assert.Equal(2, body.GetProperty("reports").GetArrayLength());
        Assert.Equal(2, body.GetProperty("totalPoints").GetInt32());
        Assert.Equal(0, body.GetProperty("readyPoints").GetInt32());
        Assert.False(body.GetProperty("ready").GetBoolean());
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.GetAsync(verification)).StatusCode);

        // The routing decision pins a road section version. Two task routes can share that version.
        await using var db = sql.CreateDbContext();
        await CrewTaskRouteTestData.InstallSchema(db);
        var section = await db.RoadSectionVersions.SingleAsync(row => row.Id == route.RouteId);
        var candidates = new[] { Guid.NewGuid(), Guid.NewGuid() };
        foreach (var candidate in candidates)
            await CrewTaskRouteTestData.SeedRoute(db, route.ProjectId, candidate, "g1", [(section.RoadSectionId, section.Id)]);
        var operations = $"/api/v1/projects/{route.ProjectId}/operations/verification-inbox";
        var pin = Assert.Single(assessed.GetProperty("candidates").EnumerateArray(), x => x.GetProperty("routeId").GetGuid() == route.RouteId);
        Assert.Equal(section.RoadSectionId, pin.GetProperty("roadSectionId").GetGuid());
        Assert.Equal(route.RouteId, pin.GetProperty("routeVersionId").GetGuid());
        Assert.Empty((await Get(pm, $"{operations}?ready=true")).GetProperty("items").EnumerateArray());
        var waiting = await Get(pm, $"{operations}?ready=false&sort=reportCodeDesc&limit=1");
        Assert.Equal(1, waiting.GetProperty("distinctCaseCount").GetInt32());
        var continuation = Uri.EscapeDataString(waiting.GetProperty("nextCursor").GetString()!);
        var remaining = await Get(pm, $"{operations}?ready=false&sort=reportCodeDesc&limit=1&cursor={continuation}");
        Assert.True(string.CompareOrdinal(waiting.GetProperty("items")[0].GetProperty("reportCode").GetString(),
            remaining.GetProperty("items")[0].GetProperty("reportCode").GetString()) > 0);
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync($"{operations}?ready=true&sort=reportCodeDesc&limit=1&cursor={continuation}")).StatusCode);
        var firstPage = await Get(pm, $"{operations}?routeId={candidates[0]}&limit=1");
        var operationsCursor = Uri.EscapeDataString(firstPage.GetProperty("nextCursor").GetString()!);
        var secondPage = await Get(pm, $"{operations}?routeId={candidates[0]}&limit=1&cursor={operationsCursor}");
        var last = Assert.Single(secondPage.GetProperty("items").EnumerateArray());
        var lastReport = last.GetProperty("reportId").GetGuid();
        var code = last.GetProperty("reportCode").GetString()!;
        var byCode = Assert.Single((await Get(pm, $"{operations}?search=%20{code.ToLowerInvariant()}%20&limit=1"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(lastReport, byCode.GetProperty("reportId").GetGuid());
        Assert.Equal(body.GetProperty("caseCode").GetString(), byCode.GetProperty("caseCode").GetString());
        Assert.Equal(code, Assert.Single(body.GetProperty("reports").EnumerateArray(),
            report => report.GetProperty("reportId").GetGuid() == lastReport).GetProperty("reportCode").GetString());
        var found = Assert.Single((await Get(pm, $"{operations}?search={lastReport:N}&status=OPEN"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(lastReport, found.GetProperty("reportId").GetGuid());
        Assert.False(found.GetProperty("isHistorical").GetBoolean());
        var expectedSource = lastReport == one.ReportId ? one : two;
        Assert.Equal(expectedSource.EvidenceA, found.GetProperty("photoEvidenceId").GetGuid());
        Assert.Equal(expectedSource.FileA, found.GetProperty("photoFileId").GetGuid());
        Assert.Equal(2, found.GetProperty("reportCount").GetInt32());
        Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync($"{operations}?search={lastReport:D}&cursor={operationsCursor}")).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await sup.GetAsync(operations)).StatusCode);

        var pending = (await Get(pm, path)).GetProperty("items")[0];
        Assert.True(!pending.TryGetProperty("routeId", out var chosen) || chosen.ValueKind == JsonValueKind.Null);
        Assert.Equal(section.Id, pending.GetProperty("roadSectionVersionId").GetGuid());
        Assert.Equal(candidates.Order(), pending.GetProperty("candidateRouteIds").EnumerateArray().Select(id => id.GetGuid()).Order());
        foreach (var candidate in candidates)
        {
            var detail = await Get(pm, $"/api/v1/projects/{route.ProjectId}/routes/{candidate}");
            var mapped = Assert.Single(detail.GetProperty("sections").EnumerateArray());
            Assert.Equal(section.RoadSectionId, mapped.GetProperty("sectionId").GetGuid());
            Assert.Equal(section.Id, mapped.GetProperty("roadSectionVersionId").GetGuid());
        }
    }

    [Fact]
    public async Task B4FieldConclusionRechecksEveryPhotoAndOnlyCommitsOnce()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var owner = await User(UserRoleCode.Reporter);
        var crew = await User(UserRoleCode.RepairCrew);
        var report = await Intake(owner.Id, 10m);
        var route = await Route(32648, false, pm: manager.Id);
        await using var factory = Factory();
        using var sup = await Bearer(factory, supervisor.Email!);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        var assessed = await Get(sup, $"/api/v1/cases/{report.CaseId}/routing?reportId={report.ReportId}");
        using var routed = await Write(sup, report.CaseId, "route", assessed.GetProperty("version").GetString()!,
            Guid.NewGuid().ToString(), new
            {
                report.ReportId,
                route.ProjectId,
                route.RouteId,
                EvaluationVersion = assessed.GetProperty("evaluationVersion").GetString()
            });
        Assert.Equal(HttpStatusCode.OK, routed.StatusCode);
        var url = $"/api/v1/cases/{report.CaseId}/verification";
        var initial = await Get(pm, url);
        var taskId = Guid.NewGuid();
        var files = new List<Guid>();
        await using var db = sql.CreateDbContext();
        for (var i = 0; i < 3; i++)
        {
            var id = Guid.NewGuid();
            var now = DateTimeOffset.UtcNow;
            var file = StoredFile.Create(id, $"uploads/{id:N}", "before.jpg", "image/jpeg", 4,
                new string('a', 64), crew.Id, now, null);
            var upload = UploadSession.Create(Guid.NewGuid(), id, crew.Id, file.StorageUri, "BEFORE", file.MimeType,
                4, file.Checksum, 8388608, now.AddHours(1));
            upload.StartUploading("fixture", now);
            db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), id, route.ProjectId, taskId, crew.Id, "BEFORE", now));
            await db.SaveChangesAsync();
            upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
            await db.SaveChangesAsync();
            upload.MarkVerified();
            await db.SaveChangesAsync();
            files.Add(id);
        }
        var point = await B4VerificationSchema.SeedFieldAsync(sql, route.ProjectId, Guid.NewGuid(), route.RouteId,
            report.CaseId, report.ReportId, report.EvidenceA, files.ToArray(), 10, 105);
        var pending = await Get(pm, url);
        Assert.Equal("needs_link", pending.GetProperty("reports")[0].GetProperty("points")[0].GetProperty("missingReason").GetString());
        var source = await db.Set<ReporterFieldSource>().SingleAsync(x => x.PointId == point);
        source.Outcome = "NO_DEFECT";
        source.Reason = "Surface intact";
        await db.SaveChangesAsync();
        using var read = await pm.GetAsync(url);
        var current = await read.Content.ReadFromJsonAsync<JsonElement>();
        Assert.True(current.GetProperty("ready").GetBoolean());
        var operations = $"/api/v1/projects/{route.ProjectId}/operations/verification-inbox?search={report.ReportId:N}";
        var ready = Assert.Single((await Get(pm, operations + "&ready=true")).GetProperty("items").EnumerateArray());
        Assert.Equal(report.FileA, ready.GetProperty("photoFileId").GetGuid());
        Assert.True(ready.GetProperty("ready").GetBoolean());
        Assert.Empty((await Get(pm, operations + "&ready=false")).GetProperty("items").EnumerateArray());
        var version = current.GetProperty("version").GetString()!;
        Assert.Equal(version, read.Headers.ETag!.Tag.Trim('"'));
        var evidenceIds = current.GetProperty("evidenceIds").EnumerateArray().Select(x => x.GetGuid()).ToArray();
        Assert.Equal(3, evidenceIds.Length);
        var body = new { outcome = "NO_DEFECT", defectIds = Array.Empty<Guid>(), evidenceIds, reason = "Checked every point" };
        using var stale = await Write(pm, report.CaseId, "conclusions", initial.GetProperty("version").GetString()!, Guid.NewGuid().ToString(), body);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var partial = await Write(pm, report.CaseId, "conclusions", version, Guid.NewGuid().ToString(), body with { evidenceIds = evidenceIds[..2] });
        Assert.Equal(HttpStatusCode.Conflict, partial.StatusCode);
        using var wrong = await Write(pm, report.CaseId, "conclusions", version, Guid.NewGuid().ToString(), body with { evidenceIds = files.ToArray() });
        Assert.NotEqual(HttpStatusCode.OK, wrong.StatusCode);
        var key = Guid.NewGuid().ToString();
        using var accepted = await Write(pm, report.CaseId, "conclusions", version, key, body);
        Assert.True(accepted.StatusCode == HttpStatusCode.OK, await accepted.Content.ReadAsStringAsync());
        using var replay = await Write(pm, report.CaseId, "conclusions", version, key, body);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        using var second = await Write(pm, report.CaseId, "conclusions", version, Guid.NewGuid().ToString(), body);
        Assert.Equal(HttpStatusCode.PreconditionFailed, second.StatusCode);
        Assert.Equal(3, await db.Database.SqlQuery<int>($"SELECT COUNT(*) AS [Value] FROM dbo.CaseFieldConclusionEvidence WHERE SourceId={source.Id}").SingleAsync());
        Assert.Empty(await db.Set<CasePublication>().Where(p => EF.Property<Guid>(p, "CaseId") == report.CaseId).ToArrayAsync());
        // FIELD evidence belongs to the internal conclusion. Reporter updates do not grant access to Crew files.
        var caseVersion = (await Get(pm, $"/api/v1/cases/{report.CaseId}")).GetProperty("version").GetString()!;
        var publication = new
        {
            reportIds = new[] { report.ReportId },
            defectIds = Array.Empty<Guid>(),
            evidenceIds = Array.Empty<Guid>(),
            summary = "No road defect was found at the reported point."
        };
        using var hidden = await Write(pm, report.CaseId, "publications", caseVersion, Guid.NewGuid().ToString(),
            publication with { evidenceIds = evidenceIds });
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
        using var published = await Write(pm, report.CaseId, "publications", caseVersion, Guid.NewGuid().ToString(), publication);
        Assert.True(published.StatusCode == HttpStatusCode.Created, await published.Content.ReadAsStringAsync());
        using var reporter = await Bearer(factory, owner.Email!);
        var own = await Get(reporter, $"/api/v1/reports/{report.ReportId}");
        Assert.Contains(publication.summary, own.GetRawText());
        foreach (var id in files.Concat(evidenceIds)) Assert.DoesNotContain(id.ToString(), own.GetRawText());
        var progress = await Get(reporter, $"/api/v1/me/reports/{report.ReportId}/progress");
        Assert.False(progress.GetProperty("complete").GetBoolean());
        Assert.Equal(0, progress.GetProperty("total").GetInt32());
    }

    [Theory]
    [InlineData(EvidenceLocationSource.Manual)]
    [InlineData(EvidenceLocationSource.Exif)]
    public async Task B4OnlyLiveCaptureIsAGpsFixEvenWithAnAccuracyClaim(EvidenceLocationSource origin)
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id, 1m, origin: origin);
        var route = await Route(32648, false);
        await using var factory = Factory();
        using var sup = await Bearer(factory, supervisor.Email!);
        var assessed = await Get(sup, $"/api/v1/cases/{source.CaseId}/routing?reportId={source.ReportId}");
        Assert.DoesNotContain(assessed.GetProperty("candidates").EnumerateArray(), c => c.GetProperty("eligible").GetBoolean());
        using var response = await Write(sup, source.CaseId, "route", assessed.GetProperty("version").GetString()!,
            Guid.NewGuid().ToString(), new
            {
                source.ReportId,
                route.ProjectId,
                route.RouteId,
                evaluationVersion = assessed.GetProperty("evaluationVersion").GetString()
            });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("gps_invalid", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    [Fact]
    public async Task B4LinkAndSplitKeepEveryPoint()
    {
        var supervisor = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var a = await Intake(reporter.Id, 10m);
        var b = await Intake(reporter.Id, 8m);
        var route = await Route(32648, false, pm: manager.Id);
        await using var factory = Factory();
        using var sup = await Bearer(factory, supervisor.Email!);
        using var pm = await WebCookieTestClient.Login(factory, manager.Email!);
        async Task<string> Assign(Source report)
        {
            var assessed = await Get(sup, $"/api/v1/cases/{report.CaseId}/routing?reportId={report.ReportId}");
            using var assigned = await Write(sup, report.CaseId, "route", assessed.GetProperty("version").GetString()!,
                Guid.NewGuid().ToString(), new
                {
                    report.ReportId,
                    route.ProjectId,
                    route.RouteId,
                    evaluationVersion = assessed.GetProperty("evaluationVersion").GetString()
                });
            Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
            return (await Get(pm, $"/api/v1/cases/{report.CaseId}")).GetProperty("version").GetString()!;
        }
        var target = await Assign(a);
        var source = await Assign(b);
        var path = $"/api/v1/cases/{a.CaseId}/verification";
        var original = (await Get(pm, $"/api/v1/cases/{b.CaseId}/verification")).GetProperty("reports")[0]
            .GetProperty("points")[0].GetProperty("pointId").GetGuid();
        using var joined = await Write(pm, a.CaseId, "report-links", target, Guid.NewGuid().ToString(),
            new { reportIds = new[] { b.ReportId }, sourceCaseVersions = new Dictionary<Guid, string> { [b.CaseId] = source }, reason = "Same route" });
        Assert.True(joined.IsSuccessStatusCode, await joined.Content.ReadAsStringAsync());
        var groups = (await Get(pm, path)).GetProperty("reports").EnumerateArray().ToArray();
        Assert.Equal(2, groups.Length);
        Assert.Equal(original, groups.Single(g => g.GetProperty("reportId").GetGuid() == b.ReportId)
            .GetProperty("points")[0].GetProperty("pointId").GetGuid());
        var latest = (await Get(pm, $"/api/v1/cases/{a.CaseId}")).GetProperty("version").GetString()!;
        using var split = await Write(pm, a.CaseId, "report-splits", latest, Guid.NewGuid().ToString(),
            new { reportIds = new[] { b.ReportId }, reason = "Separate incidents" });
        Assert.True(split.IsSuccessStatusCode, await split.Content.ReadAsStringAsync());
        var destination = (await split.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        Assert.Equal(original, (await Get(pm, $"/api/v1/cases/{destination}/verification")).GetProperty("reports")[0]
            .GetProperty("points")[0].GetProperty("pointId").GetGuid());
        Assert.Single((await Get(pm, path)).GetProperty("reports").EnumerateArray());
    }

    private async Task JoinUnassigned(Source source, Source other)
    {
        // Legacy multi-Report inbox fixture only; this does not grant Supervisor an HTTP merge action.
        await using (var legacy = sql.CreateDbContext())
        {
            await using var transaction = await legacy.Database.BeginTransactionAsync();
            var active = JsonSerializer.Serialize(new[] { source.ReportId, other.ReportId });
            var none = "[]";
            var now = DateTimeOffset.UtcNow;
            await legacy.Database.ExecuteSqlInterpolatedAsync($"UPDATE [IncidentCases] SET [ActiveReportIdsJson]={active},[Revision]=[Revision]+1 WHERE [Id]={source.CaseId}");
            await legacy.Database.ExecuteSqlInterpolatedAsync($"UPDATE [IncidentCases] SET [ActiveReportIdsJson]={none},[Status]={(byte)IncidentCaseStatus.Linked},[LinkedTargetCaseId]={source.CaseId},[Revision]=[Revision]+1 WHERE [Id]={other.CaseId}");
            await legacy.Set<HuyCaseReportLink>().Where(l => l.CaseId == other.CaseId && l.ReportId == other.ReportId && l.EndedAt == null)
                .ExecuteUpdateAsync(l => l.SetProperty(x => x.EndedAt, now));
            legacy.Add(new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = source.CaseId, ReportId = other.ReportId, StartedAt = now });
            await legacy.SaveChangesAsync(); await transaction.CommitAsync();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task B4RoutingCannotUseAnOlderLocationOrSkipAnotherReport(bool latestMissing)
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id, 20m, missingSupplement: latestMissing);
        if (!latestMissing) await JoinUnassigned(source, await Intake(reporter.Id, 61m));
        var route = await Route(32648, false);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var assessment = await Get(client, $"/api/v1/cases/{source.CaseId}/routing?reportId={source.ReportId}");
        var version = assessment.GetProperty("version").GetString()!;
        using var response = await Write(client, source.CaseId, "route", version, Guid.NewGuid().ToString(),
            new
            {
                reportId = source.ReportId,
                projectId = route.ProjectId,
                routeId = route.RouteId,
                evaluationVersion = assessment.GetProperty("evaluationVersion").GetString()
            });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
        Assert.Equal("gps_invalid", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await using var db = sql.CreateDbContext();
        Assert.Null((await db.IncidentCases.SingleAsync(c => c.Id == source.CaseId)).ProjectId);
        Assert.False(await db.Set<CaseRoutingEvent>().AnyAsync(e => e.CaseId == source.CaseId));
    }

    [Fact]
    public async Task B4AssignmentRejectsChangesToRouteRegistryAfterAssessment()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id, 20m);
        var target = await Route(32648, false, pm: manager.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var path = $"/api/v1/cases/{source.CaseId}/routing?reportId={source.ReportId}";
        var assessment = await Get(client, path);
        var version = assessment.GetProperty("version").GetString()!;
        var body = new
        {
            reportId = source.ReportId,
            projectId = target.ProjectId,
            routeId = target.RouteId,
            evaluationVersion = assessment.GetProperty("evaluationVersion").GetString()
        };

        using var managerClient = await WebCookieTestClient.Login(factory, manager.Email!);
        using var forbidden = await Write(managerClient, source.CaseId, "route", version, Guid.NewGuid().ToString(), body);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);

        await Route(32648, false);
        using var stale = await Write(client, source.CaseId, "route", version, Guid.NewGuid().ToString(), body);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.Equal("routing_evaluation_stale", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await using var db = sql.CreateDbContext();
        Assert.Null((await db.IncidentCases.SingleAsync(c => c.Id == source.CaseId)).ProjectId);
        Assert.False(await db.Set<CaseRoutingEvent>().AnyAsync(e => e.CaseId == source.CaseId));

        var refreshed = await Get(client, path);
        Assert.Equal(version, refreshed.GetProperty("version").GetString());
        using var accepted = await Write(client, source.CaseId, "route", version, Guid.NewGuid().ToString(),
            body with { evaluationVersion = refreshed.GetProperty("evaluationVersion").GetString() });
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);
    }

    [Fact]
    public async Task B4RoutingInboxKeepsUnassignedReportPairsUntilSupervisorAssigns()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var manager = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var eligible = await Intake(reporter.Id, 20m);
        var missingAccuracy = await Intake(reporter.Id);
        var route = await Route(32648, false);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        const string inbox = "/api/v1/routing-inbox";
        var rows = await B4RoutingInbox.ReadAllAsync(client);
        Assert.Contains(rows, row => row.GetProperty("caseId").GetGuid() == eligible.CaseId);
        Assert.Contains(rows, row =>
            row.GetProperty("caseId").GetGuid() == missingAccuracy.CaseId &&
            row.GetProperty("reportId").GetGuid() == missingAccuracy.ReportId &&
            row.GetProperty("state").GetString() == "AWAITING_ROUTING" &&
            row.GetProperty("point").GetProperty("accuracyMeters").ValueKind == JsonValueKind.Null);

        var first = await Get(client, inbox + "?limit=1");
        var cursor = first.GetProperty("nextCursor").GetString();
        Assert.NotNull(cursor);
        var second = await Get(client, $"{inbox}?limit=1&cursor={Uri.EscapeDataString(cursor)}");
        Assert.NotEqual(first.GetProperty("items")[0].GetProperty("reportId").GetGuid(),
            second.GetProperty("items")[0].GetProperty("reportId").GetGuid());

        using var managerClient = await WebCookieTestClient.Login(factory, manager.Email!);
        using var forbidden = await managerClient.GetAsync(inbox);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        const string operations = "/api/v1/operations/routing-inbox";
        var exact = Assert.Single((await Get(client, $"{operations}?search={missingAccuracy.ReportId:N}&limit=1"))
            .GetProperty("items").EnumerateArray());
        Assert.Equal(missingAccuracy.CaseId, exact.GetProperty("caseId").GetGuid());
        Assert.Equal(missingAccuracy.ReportId, exact.GetProperty("reportId").GetGuid());
        Assert.Equal(HttpStatusCode.Forbidden, (await managerClient.GetAsync($"{operations}?search={missingAccuracy.CaseId}")).StatusCode);
        var assessment = await Get(client, $"/api/v1/cases/{eligible.CaseId}/routing?reportId={eligible.ReportId}");
        using var assigned = await Write(client, eligible.CaseId, "route", assessment.GetProperty("version").GetString()!,
            Guid.NewGuid().ToString(), new
            {
                reportId = eligible.ReportId,
                projectId = route.ProjectId,
                routeId = route.RouteId,
                evaluationVersion = assessment.GetProperty("evaluationVersion").GetString()
            });
        Assert.Equal(HttpStatusCode.OK, assigned.StatusCode);
        rows = await B4RoutingInbox.ReadAllAsync(client);
        Assert.DoesNotContain(rows, row => row.GetProperty("caseId").GetGuid() == eligible.CaseId);
        Assert.Contains(rows, row => row.GetProperty("caseId").GetGuid() == missingAccuracy.CaseId);
    }

    [Fact]
    public async Task IntakeDecisionsReplayReconsiderInvalidateOnSupplementAndNeverPublishOrCreateWork()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var version = (await Get(client, $"/api/v1/cases/{source.CaseId}")).GetProperty("version").GetString()!;
        var body = new { outcome = "NEEDS_LOCATION_EVIDENCE", reason = "Selected image has no position; request source clarification", reportId = source.ReportId, evidenceId = source.MissingEvidence };
        var key = Guid.NewGuid().ToString("N");
        var workBefore = await WorkCounts();
        var first = await Write(client, source.CaseId, "routing-decisions", version, key, body);
        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        var saved = await first.Content.ReadFromJsonAsync<JsonElement>();
        var replay = await Write(client, source.CaseId, "routing-decisions", version, key, body);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(saved, await replay.Content.ReadFromJsonAsync<JsonElement>(), JsonElementComparer.Instance);
        var read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        Assert.Equal("UNASSIGNED", read.GetProperty("status").GetString());
        Assert.Equal("EFFECTIVE", read.GetProperty("routingDisposition").GetProperty("state").GetString());
        using var fresh = await WebCookieTestClient.Login(factory, sup.Email!);
        var history = await Get(fresh, $"/api/v1/cases/{source.CaseId}/routing-decisions");
        Assert.Single(history.GetProperty("items").EnumerateArray());
        var outside = await Write(client, source.CaseId, "routing-decisions", read.GetProperty("version").GetString()!, Guid.NewGuid().ToString("N"),
            new { outcome = "OUTSIDE_COMPANY_SCOPE", reason = "No GPS is not enough to declare outside", reportId = source.ReportId });
        Assert.Equal(HttpStatusCode.Conflict, outside.StatusCode);
        await using (var db = sql.CreateDbContext())
        {
            var report = await db.Reports.Include(r => r.OriginalEvidence).Include(r => r.Supplements).SingleAsync(r => r.Id == source.ReportId);
            var original = report.OriginalEvidence[0];
            report.AddSupplement(Guid.NewGuid(), "New position evidence",
                [VerifiedEvidenceReference.Create(Guid.NewGuid(), original.FileId, original.FileVersion, reporter.Id,
                    EvidenceCaptureMetadata.Create(DateTimeOffset.UtcNow, EvidenceLocationSource.Exif, 12m, 106m))], DateTimeOffset.UtcNow);
            db.Entry(report).Property<long>("Revision").CurrentValue++;
            await db.SaveChangesAsync();
        }
        var stale = await Get(fresh, $"/api/v1/cases/{source.CaseId}");
        Assert.Equal("REVIEW_REQUIRED", stale.GetProperty("routingDisposition").GetProperty("state").GetString());
        var second = await Write(fresh, source.CaseId, "routing-decisions", stale.GetProperty("version").GetString()!, Guid.NewGuid().ToString("N"), body);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        var secondBody = await second.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(saved.GetProperty("decision").GetProperty("decisionId").GetGuid(), secondBody.GetProperty("decision").GetProperty("supersedesDecisionId").GetGuid());
        await using var proof = sql.CreateDbContext();
        Assert.Equal(2, await proof.Set<CaseRoutingEvent>().CountAsync(e => e.CaseId == source.CaseId));
        Assert.Empty(await proof.Set<CasePublication>().Where(p => EF.Property<Guid>(p, "CaseId") == source.CaseId).ToArrayAsync());
        Assert.Equal(IncidentCaseStatus.Unassigned, (await proof.IncidentCases.SingleAsync(c => c.Id == source.CaseId)).Status);
        Assert.Equal(workBefore, await WorkCounts());
    }

    [Fact]
    public async Task FieldTriageWithoutGpsCannotAssignOrSupersedeIntake()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var route = await Route(32648, false, pm: pm.Id);
        var source = await Intake(reporter.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        var decision = await Write(client, source.CaseId, "routing-decisions", read.GetProperty("version").GetString()!, Guid.NewGuid().ToString(),
            new { outcome = "NEEDS_LOCATION_EVIDENCE", reason = "Field survey needed", reportId = source.ReportId });
        Assert.Equal(HttpStatusCode.OK, decision.StatusCode);
        read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        var body = new { projectId = route.ProjectId, verificationMethod = "FIELD", reason = "Grounded project scope; confirm missing GPS in field", reportId = source.ReportId, evidenceId = source.MissingEvidence };
        var key = Guid.NewGuid().ToString();
        var version = read.GetProperty("version").GetString()!;
        var triage = await Write(client, source.CaseId, "triage", version, key, body);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, triage.StatusCode);
        Assert.Equal("routing_required", (await triage.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var unpinned = await Write(client, source.CaseId, "triage", version, Guid.NewGuid().ToString(),
            new { projectId = route.ProjectId, verificationMethod = "FIELD", reason = "No source selected" });
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unpinned.StatusCode);
        read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        Assert.Equal(version, read.GetProperty("version").GetString());
        Assert.True(read.TryGetProperty("routingDisposition", out _));
        await using var db = sql.CreateDbContext();
        Assert.Null((await db.IncidentCases.SingleAsync(x => x.Id == source.CaseId)).ProjectId);
        Assert.Single(await db.Set<CaseRoutingEvent>().Where(x => x.CaseId == source.CaseId).ToListAsync());
    }

    [Fact]
    public async Task OutsideRequiresCurrentRealSourceWholeCaseAttestationAndKeepsAppendOnlyHistory()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var route = await Route(32648, false);
        var source = await Intake(reporter.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        await Coverage(client, route, sup.Id);
        var other = await Intake(reporter.Id);
        await JoinUnassigned(source, other);
        var candidate = await Candidate(client, source, source.EvidenceA, route.RouteId);
        var properties = candidate.GetProperty("route");
        var pin = Assert.Single(properties.GetProperty("coveragePins").EnumerateArray());
        var attestation = new
        {
            scopeReason = "Whole Case compared against the identified authoritative coverage boundaries",
            conflictResolution = "Reviewed all three original photographs; this attestation records the limited external location, without treating missing GPS as outside",
            temporalBasis = "SERVER_RECEIVED_AT",
            reports = new[] { new { reportId = source.ReportId, evidenceId = source.EvidenceA,
                locationReason = "Reviewed exact image and the versioned road scope",
                responsibilityReason = "Supervisor attests that the reported damage is outside the sourced coverage; this is not a machine distance decision",
                sourceReferences = new[] { new { kind = "ROUTE_VERSION", id = route.RouteId, version = properties.GetProperty("geometryHash").GetString() },
                    new { kind = "COVERAGE_MAPPING", id = pin.GetProperty("id").GetGuid(), version = pin.GetProperty("version").GetString() } } } }
        };
        var read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        var version = read.GetProperty("version").GetString()!;
        var incomplete = await Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(),
            new { outcome = "OUTSIDE_COMPANY_SCOPE", reason = "One Report must not reject a multi-Report Case", reportId = source.ReportId, attestation });
        Assert.Equal(HttpStatusCode.Conflict, incomplete.StatusCode);
        Assert.Equal("routing_attestation_incomplete", (await incomplete.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        attestation = attestation with { reports = [attestation.reports[0], attestation.reports[0] with { reportId = other.ReportId, evidenceId = other.EvidenceA }] };
        var body = new { outcome = "OUTSIDE_COMPANY_SCOPE", reason = "Source-backed Supervisor intake attestation", reportId = source.ReportId, evidenceId = source.EvidenceA, attestation };
        var key = Guid.NewGuid().ToString();
        var result = await Write(client, source.CaseId, "routing-decisions", version, key, body);
        Assert.True(result.StatusCode == HttpStatusCode.OK, await result.Content.ReadAsStringAsync() + _logs.CombinedEntries);
        Assert.Equal(HttpStatusCode.OK, (await Write(client, source.CaseId, "routing-decisions", version, key, body)).StatusCode);
        var saved = await result.Content.ReadFromJsonAsync<JsonElement>();
        read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        Assert.Equal("OUTSIDE_COMPANY_SCOPE", read.GetProperty("routingDisposition").GetProperty("outcome").GetString());
        Assert.Equal("UNASSIGNED", read.GetProperty("status").GetString());
        // A changed Defect lineage must invalidate the decision even if its obligation/mapping rows stay unchanged.
        await using (var changed = sql.CreateDbContext())
        {
            var defect = await changed.Defects.SingleAsync(d => d.RoadSectionVersionId == route.RouteId);
            await changed.Database.ExecuteSqlInterpolatedAsync($"UPDATE [Defects] SET [RoadSectionVersionId]=NULL WHERE [Id]={defect.Id}");
            var invalidated = await Get(client, $"/api/v1/cases/{source.CaseId}");
            Assert.Equal("REVIEW_REQUIRED", invalidated.GetProperty("routingDisposition").GetProperty("state").GetString());
            Assert.Equal(JsonValueKind.Null, invalidated.GetProperty("routingDisposition").GetProperty("outcome").ValueKind);
            await changed.Database.ExecuteSqlInterpolatedAsync($"UPDATE [Defects] SET [RoadSectionVersionId]={route.RouteId} WHERE [Id]={defect.Id}");
        }
        Assert.Equal(HttpStatusCode.Conflict, (await Write(client, source.CaseId, "routing-decisions", version, key,
            new { outcome = "NEEDS_LOCATION_EVIDENCE", reason = "Changed payload", reportId = source.ReportId })).StatusCode);
        await using var proof = sql.CreateDbContext();
        var id = saved.GetProperty("decision").GetProperty("decisionId").GetGuid();
        await Assert.ThrowsAsync<Microsoft.Data.SqlClient.SqlException>(() => proof.Database.ExecuteSqlInterpolatedAsync($"UPDATE [CaseRoutingEvents] SET [Reason]='rewrite' WHERE [Id]={id}"));
        Assert.Equal(1, await proof.Set<CaseRoutingEvent>().CountAsync(e => e.CaseId == source.CaseId));
        var oldRoute = await proof.RoadSectionVersions.SingleAsync(v => v.Id == route.RouteId);
        oldRoute.ClearCurrent(); await proof.SaveChangesAsync();
        var currentRoute = RoadSectionVersion.Create(Guid.NewGuid(), oldRoute.RoadSectionId, 2, true,
            (LineString)oldRoute.Geometry.Copy(), DateTimeOffset.UtcNow, "A new confirmed geometry does not replace historical obligation pins");
        proof.Add(currentRoute); await proof.SaveChangesAsync();
        var mapFeatures = new List<JsonElement>();
        string? mapCursor = null;
        do
        {
            var map = await Get(client, "/api/v1/company/road-map?limit=100" +
                (mapCursor is null ? "" : "&cursor=" + Uri.EscapeDataString(mapCursor)));
            mapFeatures.AddRange(map.GetProperty("features").EnumerateArray().Select(f => f.Clone()));
            mapCursor = map.GetProperty("nextCursor").GetString();
        } while (mapCursor is not null);
        var historical = Assert.Single(mapFeatures, f => f.GetProperty("id").GetGuid() == route.RouteId);
        Assert.False(historical.GetProperty("properties").GetProperty("isCurrent").GetBoolean());
        Assert.Single(historical.GetProperty("properties").GetProperty("obligationGeometryPins").EnumerateArray());
        Assert.Contains(mapFeatures, f => f.GetProperty("id").GetGuid() == currentRoute.Id);
        var newCandidate = await Candidate(client, source, source.EvidenceA, currentRoute.Id);
        Assert.Empty(newCandidate.GetProperty("route").GetProperty("coveragePins").EnumerateArray());
        var stale = await Get(client, $"/api/v1/cases/{source.CaseId}");
        Assert.Equal("REVIEW_REQUIRED", stale.GetProperty("routingDisposition").GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, stale.GetProperty("routingDisposition").GetProperty("outcome").ValueKind);
    }

    [Fact]
    public async Task RoutingDecisionChecksCsrfRoleScopeStaleVersionAndSerializesConcurrentWriters()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id);
        var other = await Intake(reporter.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var read = await Get(client, $"/api/v1/cases/{source.CaseId}");
        var version = read.GetProperty("version").GetString()!;
        var body = new { outcome = "NEEDS_LOCATION_EVIDENCE", reason = "Current Case evidence lacks position", reportId = source.ReportId };
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.Forbidden, (await Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(), body)).StatusCode);
        await WebCookieTestClient.RefreshCsrf(client);
        Assert.Equal(HttpStatusCode.NotFound, (await Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(),
            new { body.outcome, body.reason, reportId = other.ReportId })).StatusCode);
        using var manager = await WebCookieTestClient.Login(factory, pm.Email!);
        Assert.Equal(HttpStatusCode.Forbidden, (await Write(manager, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(), body)).StatusCode);
        using var bearer = await Bearer(factory, sup.Email!);
        var results = await Task.WhenAll(Write(bearer, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(), body),
            Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(), body));
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.OK);
        Assert.Single(results, r => r.StatusCode == HttpStatusCode.PreconditionFailed);
        await using var db = sql.CreateDbContext();
        Assert.Equal(1, await db.Set<CaseRoutingEvent>().CountAsync(e => e.CaseId == source.CaseId));
        Assert.Equal(1, await db.AuditLogs.CountAsync(a => a.EntityId == source.CaseId && a.EventType == "case_routing_decided"));
    }

    [Fact]
    public async Task SupplementAndChangedLinksRespectCaseProjectScopeAndInvalidateOldEvaluations()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var pm = await User(UserRoleCode.ProjectManager);
        var outsider = await User(UserRoleCode.ProjectManager);
        var reporter = await User(UserRoleCode.Reporter);
        var source = await Intake(reporter.Id);
        var other = await Intake(reporter.Id);
        var route = await Route(32649, false, pm: pm.Id);
        Guid supplementEvidence;
        Guid supplement;
        await using (var db = sql.CreateDbContext())
        {
            var report = await db.Reports.Include(r => r.OriginalEvidence).Include(r => r.Supplements).SingleAsync(r => r.Id == source.ReportId);
            var original = report.OriginalEvidence[0];
            supplementEvidence = Guid.NewGuid(); supplement = Guid.NewGuid();
            report.AddSupplement(supplement, "Separately located supplement", [VerifiedEvidenceReference.Create(supplementEvidence,
                original.FileId, original.FileVersion, reporter.Id, EvidenceCaptureMetadata.Create(DateTimeOffset.UtcNow,
                    EvidenceLocationSource.Capture, 10m, 111m, 7m))], DateTimeOffset.UtcNow);
            db.Entry(report).Property<long>("Revision").CurrentValue++;
            await db.SaveChangesAsync();
        }
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        var evaluation = await Get(client, CandidatePath(source, supplementEvidence));
        Assert.Equal(supplement, evaluation.GetProperty("source").GetProperty("supplementId").GetGuid());
        Assert.Equal(111m, evaluation.GetProperty("source").GetProperty("longitude").GetDecimal());
        var candidate = await Candidate(client, source, supplementEvidence, route.RouteId);
        Assert.InRange(candidate.GetProperty("distanceMeters").GetDouble(), 0, .01);
        var version = (await Get(client, $"/api/v1/cases/{source.CaseId}")).GetProperty("version").GetString()!;
        await Route(32648, false);
        Assert.Equal(HttpStatusCode.Conflict, (await Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(),
            new
            {
                outcome = "NEEDS_LOCATION_EVIDENCE",
                reason = "Old evaluation must not be silently repinned",
                reportId = source.ReportId,
                evidenceId = supplementEvidence,
                routingEvaluationVersion = evaluation.GetProperty("evaluationVersion").GetString()
            })).StatusCode);
        var assessment = await Get(client, $"/api/v1/cases/{source.CaseId}/routing?reportId={source.ReportId}");
        var assigned = await Write(client, source.CaseId, "route", version, Guid.NewGuid().ToString(),
            new
            {
                projectId = route.ProjectId,
                reportId = source.ReportId,
                routeId = route.RouteId,
                evaluationVersion = assessment.GetProperty("evaluationVersion").GetString()
            });
        Assert.True(assigned.StatusCode == HttpStatusCode.OK, await assigned.Content.ReadAsStringAsync());
        using var manager = await WebCookieTestClient.Login(factory, pm.Email!);
        var updated = (await assigned.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("version").GetString()!;
        var method = new { projectId = route.ProjectId, verificationMethod = "FIELD", reason = "Grounded scope pending verification" };
        Assert.Equal(HttpStatusCode.Forbidden, (await Write(client, source.CaseId, "triage", updated, Guid.NewGuid().ToString(), method)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Write(manager, source.CaseId, "triage", updated, Guid.NewGuid().ToString(), method)).StatusCode);
        using var wrong = await WebCookieTestClient.Login(factory, outsider.Email!);
        var scoped = await Get(manager, CandidatePath(source, supplementEvidence) + "&limit=100");
        Assert.All(scoped.GetProperty("candidates").EnumerateArray(), c => Assert.Equal(route.ProjectId, c.GetProperty("route").GetProperty("projectId").GetGuid()));
        Assert.Equal(HttpStatusCode.Forbidden, (await wrong.GetAsync(CandidatePath(source, supplementEvidence))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await manager.GetAsync($"/api/v1/cases/{source.CaseId}/routing-candidates?reportId={other.ReportId}&evidenceId={other.EvidenceA}")).StatusCode);
        await using (var db = sql.CreateDbContext())
            await db.ProjectMembers.Where(m => m.ProjectId == route.ProjectId && m.UserId == pm.Id)
                .ExecuteUpdateAsync(m => m.SetProperty(x => x.Status, ProjectMemberStatus.Ended));
        Assert.Equal(HttpStatusCode.Forbidden, (await manager.GetAsync(CandidatePath(source, supplementEvidence))).StatusCode);
        await using (var db = sql.CreateDbContext())
            await db.Set<HuyCaseReportLink>().Where(l => l.CaseId == source.CaseId && l.ReportId == source.ReportId && l.EndedAt == null)
                .ExecuteUpdateAsync(l => l.SetProperty(x => x.EndedAt, DateTimeOffset.UtcNow));
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(CandidatePath(source, supplementEvidence))).StatusCode);
    }

    private async Task<JsonElement> Candidate(HttpClient client, Source source, Guid evidence, Guid routeId)
    {
        string? cursor = null;
        do
        {
            var page = await Get(client, CandidatePath(source, evidence) + "&limit=100" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor)));
            foreach (var candidate in page.GetProperty("candidates").EnumerateArray())
                if (candidate.GetProperty("route").GetProperty("routeVersionId").GetGuid() == routeId) return candidate;
            cursor = page.GetProperty("nextCursor").GetString();
        } while (cursor is not null);
        throw new InvalidOperationException("Expected canonical route was missing from all routing pages.");
    }

    [Fact]
    public async Task TestOnlyCoverageIsVisibleAsProvenanceButCannotAuthorizeOutsideAttestation()
    {
        var sup = await User(UserRoleCode.Supervisor);
        var reporter = await User(UserRoleCode.Reporter);
        var route = await Route(32648, false);
        var source = await Intake(reporter.Id);
        await using var factory = Factory();
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        await Coverage(client, route, sup.Id, synthetic: true);
        var candidate = await Candidate(client, source, source.EvidenceA, route.RouteId);
        var properties = candidate.GetProperty("route");
        var coverage = Assert.Single(properties.GetProperty("coveragePins").EnumerateArray());
        Assert.Equal("TEST_ONLY", coverage.GetProperty("provenance").GetString());
        Assert.Equal("UNKNOWN", candidate.GetProperty("responsibility").GetString());
        Assert.Contains("TEST_ONLY_MAPPING", candidate.GetProperty("missingReasons").EnumerateArray().Select(r => r.GetString()));
        var version = (await Get(client, $"/api/v1/cases/{source.CaseId}")).GetProperty("version").GetString()!;
        var response = await Write(client, source.CaseId, "routing-decisions", version, Guid.NewGuid().ToString(), new
        {
            outcome = "OUTSIDE_COMPANY_SCOPE",
            reason = "Synthetic sources must never become authoritative",
            reportId = source.ReportId,
            attestation = new
            {
                scopeReason = "Explicit scope claim",
                conflictResolution = "Reviewed all current Reports",
                temporalBasis = "SERVER_RECEIVED_AT",
                reports = new[] { new { reportId = source.ReportId, evidenceId = source.EvidenceA,
                    locationReason = "Selected evidence location", responsibilityReason = "Cannot promote this source",
                    sourceReferences = new[] {
                        new { kind = "ROUTE_VERSION", id = route.RouteId, version = properties.GetProperty("geometryHash").GetString() },
                        new { kind = "COVERAGE_MAPPING", id = coverage.GetProperty("id").GetGuid(), version = coverage.GetProperty("version").GetString() } } } }
            }
        });
        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("routing_responsibility_unresolved", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        await using var db = sql.CreateDbContext();
        Assert.False(await db.Set<CaseRoutingEvent>().AnyAsync(e => e.CaseId == source.CaseId));
    }

    private async Task Coverage(HttpClient supervisor, RouteIds route, Guid actor, bool synthetic = false)
    {
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var version = await db.RoadSectionVersions.SingleAsync(r => r.Id == route.RouteId);
        var type = DefectType.Create("ROUTING-" + Guid.NewGuid().ToString("N"), "Isolated routing authority fixture");
        var defect = Defect.Create(Guid.NewGuid(), route.ProjectId, route.RouteId, null, type.Code, null,
            DefectSeverity.Low, DefectStatus.Open, new Point(500000, 1105412.4913010783) { SRID = 32648 }, now);
        db.AddRange(type, defect); await db.SaveChangesAsync();
        var obligation = RepairObligation.Create(Guid.NewGuid(), route.ProjectId, defect.Id, RepairObligationKind.FormalRepair, true,
            RepairActualScope.Create(Guid.NewGuid(), version.RoadSectionId, "ROUTING_ISOLATED_FRAME", "Isolated authority fixture", 1, 20, 0, 2));
        db.Add(RepairPackage.Create(Guid.NewGuid(), route.ProjectId, defect.Id, [obligation])); await db.SaveChangesAsync();
        var purpose = synthetic ? "TEST_ONLY_COVERAGE" : UploadAdmissionPolicy.MaintenanceBasis;
        var file = StoredFile.Create(Guid.NewGuid(), (synthetic ? "TEST_ONLY/" : "isolated-routing-authority/") + Guid.NewGuid(), "source.pdf", "application/pdf", 4, new string('b', 64), actor, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), file.Id, actor, file.StorageUri, purpose, file.MimeType, 4, file.Checksum, 8388608, now.AddHours(1));
        upload.StartUploading("isolated-routing", now); db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, route.ProjectId, route.ProjectId, actor, purpose, now));
        await db.SaveChangesAsync(); upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now); await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
        var document = HandoverDocument.Create(Guid.NewGuid(), route.ProjectId, "ROUTING-AUTHORITY", DateOnly.FromDateTime(now.UtcDateTime.AddDays(-2)), actor, file.Id, "Isolated source fixture; not proof of a deployed real document");
        db.Add(document); await db.SaveChangesAsync();
        var path = $"/api/v1/projects/{route.ProjectId}/road-coverage";
        var read = await Get(supervisor, path);
        var handover = Assert.Single(read.GetProperty("sources").EnumerateArray(), s => s.GetProperty("kind").GetString() == "HANDOVER");
        var maintenance = Assert.Single(read.GetProperty("sources").EnumerateArray(), s => s.GetProperty("kind").GetString() == "MAINTENANCE_BASIS");
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new
            {
                scopeObligationId = obligation.Id,
                expectedScopeHash = read.GetProperty("scopes")[0].GetProperty("scopeHash").GetString(),
                handoverDocumentId = document.Id,
                handoverVersion = handover.GetProperty("version").GetString(),
                sourceKind = "MAINTENANCE_BASIS",
                sourceId = file.Id,
                sourceVersion = maintenance.GetProperty("version").GetString(),
                applicableFromUtc = now.AddDays(-1),
                applicableToUtc = now.AddDays(1),
                provenance = synthetic ? "TEST_ONLY" : "REAL_SOURCE",
                reason = "Isolated authoritative input fixture for routing HTTP checks"
            })
        };
        request.Headers.TryAddWithoutValidation("If-Match", '"' + read.GetProperty("version").GetString() + '"');
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await supervisor.SendAsync(request);
        Assert.True(response.StatusCode == HttpStatusCode.Created, await response.Content.ReadAsStringAsync() + _logs.CombinedEntries);
    }

    private sealed record Source(Guid CaseId, Guid ReportId, Guid EvidenceA, Guid EvidenceB, Guid MissingEvidence, Guid FileA);
    private sealed record RouteIds(Guid ProjectId, Guid RouteId);
    private async Task<(int Outbox, int Defects, int FieldTasks, int ProcessingJobs)> WorkCounts()
    {
        await using var db = sql.CreateDbContext();
        return (await db.OutboxMessages.CountAsync(), await db.Defects.CountAsync(),
            await db.FieldInspectionTasks.CountAsync(), await db.ProcessingJobs.CountAsync());
    }
    private Task<ApplicationUser> User(UserRoleCode role) => sql.CreateUserAsync("ROUTING-" + Guid.NewGuid().ToString("N"), "Current1!", role);
    private async Task<RouteIds> Route(int srid, bool closed, bool native = false, Guid? pm = null, LineString? testShape = null)
    {
        await using var db = sql.CreateDbContext();
        var project = Project.Create(Guid.NewGuid(), "MAP-" + Guid.NewGuid().ToString("N"), "Routing map", null, srid, null, null, DateTimeOffset.UtcNow);
        if (closed) project.Status = ProjectStatus.Closed;
        var section = RoadSection.Create(Guid.NewGuid(), project.Id, "R1", "Road map test");
        var shape = testShape ?? new LineString([new Coordinate(499000, 1105412.4913010783), new Coordinate(501000, 1105412.4913010783)]);
        shape.SRID = srid;
        var route = RoadSectionVersion.Create(Guid.NewGuid(), section.Id, 1, true, shape, DateTimeOffset.UtcNow, "Reference geometry");
        db.AddRange(project, section);
        if (native)
        {
            var profile = new CrsProfileRevision
            {
                Id = Guid.NewGuid(),
                ProjectId = project.Id,
                Code = "NATIVE",
                Revision = 1,
                SourceSrid = srid,
                SampleOnly = true,
                Status = "CANDIDATE",
                CreatedAt = DateTimeOffset.UtcNow,
                PayloadJson = "{}",
                CreatedBy = await db.Users.Where(u => u.RoleCode == UserRoleCode.Supervisor).Select(u => u.Id).FirstAsync()
            };
            route.PinNativeProfile(profile.Id); db.Add(profile);
        }
        if (pm is Guid manager) db.Add(ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, manager, DateOnly.FromDateTime(DateTime.UtcNow.AddDays(-1))));
        db.Add(route); await db.SaveChangesAsync();
        return new(project.Id, route.Id);
    }
    private async Task<Source> Intake(Guid owner, decimal? firstAccuracy = null, bool missingSupplement = false, EvidenceLocationSource origin = EvidenceLocationSource.Capture)
    {
        await using var db = sql.CreateDbContext();
        await B4VerificationSchema.EnsureAsync(sql);
        var references = new List<VerifiedEvidenceReference>();
        var files = new List<Guid>();
        for (var i = 0; i < 3; i++)
        {
            var file = StoredFile.Create(Guid.NewGuid(), "routing/" + Guid.NewGuid().ToString("N"), "image.jpg", "image/jpeg", 4, new string('a', 64), owner, DateTimeOffset.UtcNow, null);
            var upload = UploadSession.Create(Guid.NewGuid(), file.Id, owner, file.StorageUri, "REPORT_PHOTO", "image/jpeg", 4, file.Checksum, 8 * 1024 * 1024, DateTimeOffset.UtcNow.AddHours(1));
            upload.StartUploading("routing-test", DateTimeOffset.UtcNow); db.AddRange(file, upload, FileScope.CreatePrivate(Guid.NewGuid(), file.Id, owner, DateTimeOffset.UtcNow));
            await db.SaveChangesAsync(); upload.StartVerification(Convert.ToBase64String(upload.RowVersion), DateTimeOffset.UtcNow); await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
            references.Add(VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, Convert.ToBase64String(upload.RowVersion), owner,
                i == 2 ? EvidenceCaptureMetadata.Create(null, EvidenceLocationSource.Unknown) : EvidenceCaptureMetadata.Create(DateTimeOffset.UtcNow.AddDays(-5).AddMinutes(-i),
                    i == 0 ? origin : EvidenceLocationSource.Manual, 10m, 105m + i, i == 0 ? firstAccuracy : null)));
            files.Add(file.Id);
        }
        var report = Report.Create(Guid.NewGuid(), owner, "Routing source", DateTimeOffset.UtcNow, missingSupplement ? references.Take(2).ToArray() : references);
        if (missingSupplement)
            report.AddSupplement(Guid.NewGuid(), "Location missing", [references[2]], DateTimeOffset.UtcNow);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, DateTimeOffset.UtcNow);
        db.AddRange(report, incident, new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = DateTimeOffset.UtcNow });
        db.Entry(report).Property<long>("Revision").CurrentValue = 1; db.Entry(incident).Property<long>("Revision").CurrentValue = 1;
        await db.SaveChangesAsync();
        return new(incident.Id, report.Id, references[0].EvidenceId, references[1].EvidenceId, references[2].EvidenceId, files[0]);
    }
    private static string CandidatePath(Source source, Guid evidence) => $"/api/v1/cases/{source.CaseId}/routing-candidates?reportId={source.ReportId}&evidenceId={evidence}";
    private async Task<JsonElement> Get(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        Assert.True(response.StatusCode == HttpStatusCode.OK, $"{response.StatusCode}: {await response.Content.ReadAsStringAsync()} {_logs.CombinedEntries}");
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var destination = Environment.GetEnvironmentVariable("RG_ROUTING_HTTP_EVIDENCE");
        if (destination is not null)
            await File.AppendAllTextAsync(destination, JsonSerializer.Serialize(new
            {
                path,
                status = (int)response.StatusCode,
                etag = response.Headers.ETag?.Tag,
                body
            }) + Environment.NewLine);
        return body;
    }
    private static Task<HttpResponseMessage> Write(HttpClient client, Guid id, string action, string version, string key, object body)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{id}/{action}") { Content = JsonContent.Create(body) };
        request.Headers.TryAddWithoutValidation("If-Match", $"\"{version}\""); request.Headers.Add("Idempotency-Key", key);
        return client.SendAsync(request);
    }
    private static async Task<HttpClient> Bearer(AuthenticationWebApplicationFactory factory, string email)
    {
        var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost"), HandleCookies = false });
        var response = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        return client;
    }
    private sealed class JsonElementComparer : IEqualityComparer<JsonElement>
    {
        internal static readonly JsonElementComparer Instance = new();
        public bool Equals(JsonElement x, JsonElement y) => x.GetRawText() == y.GetRawText();
        public int GetHashCode(JsonElement value) => value.GetRawText().GetHashCode(StringComparison.Ordinal);
    }
}
