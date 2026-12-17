using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Inspections;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.TestFixtures;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Storage;
using Xunit;

namespace RoadGuardSystem.ApiTests.Defects;

[Collection(AuthenticationApiFixture.Name)]
public sealed class B4SourceDecisionHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task EmptyWorklistHasRouteScopedVersionAndSupervisorCanOnlyRead()
    {
        var seed = await Setup();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        using var sup = await WebCookieTestClient.Login(factory, (await User(UserRoleCode.Supervisor)).Email!);
        using var foreign = await WebCookieTestClient.Login(factory, (await User(UserRoleCode.ProjectManager)).Email!);
        var empty = await Page(pm, seed.Worklist);
        Assert.Empty(empty.Body.GetProperty("items").EnumerateArray());
        Assert.Equal(empty.ETag, (await Page(sup, seed.Worklist)).ETag);
        Assert.NotEqual(empty.ETag, (await Page(pm, seed.Worklist.Replace(seed.Route.ToString(), seed.Other.ToString()))).ETag);
        await Error(await foreign.GetAsync(seed.Worklist), 403, "access_forbidden");
        await Error(await pm.GetAsync(seed.Worklist + "&limit=101"), 400, "bad_request");
        await Error(await pm.GetAsync(seed.Worklist.Replace(seed.Route.ToString(), Guid.NewGuid().ToString())), 404, "not_found");
        await Error(await Send(sup, seed, Create(Guid.NewGuid(), Guid.NewGuid()), empty.ETag), 403, "access_forbidden");
        await Error(await Send(pm, seed, Create(Guid.NewGuid(), Guid.NewGuid()), null), 428, "precondition_required");
    }

    [Fact]
    public async Task EmptyRouteDensityAndEvidenceAccessAreScoped()
    {
        var seed = await Setup();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var density = await pm.GetFromJsonAsync<JsonElement>(seed.Density + "?from=2026-01-01&to=2027-01-01");
        Assert.Equal(0, density.GetProperty("distinctCount").GetInt32());
        Assert.False(string.IsNullOrEmpty(density.GetProperty("geometryVersion").GetString()));
        await Error(await pm.GetAsync(seed.Density + "?from=2026-01-01&to=2026-01-01"), 400, "bad_request");
        await Error(await pm.GetAsync(seed.Evidence(Guid.NewGuid(), Guid.NewGuid())), 403, "evidence_forbidden");
    }

    [Fact]
    public async Task FieldProofIsBoundToActorPointAndCurrentUpload()
    {
        var seed = await Setup();
        var a = await Source(seed);
        var b = await Source(seed);
        var photos = new Photos();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<IUploadObjectStorage>();
            services.AddSingleton<IUploadObjectStorage>(photos);
        });
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        using var sup = await WebCookieTestClient.Login(factory, (await User(UserRoleCode.Supervisor)).Email!);
        var path = seed.Evidence(a.Id, a.File);
        var preview = await pm.GetFromJsonAsync<JsonElement>(path);
        var url = preview.GetProperty("contentUrl").GetString()!;
        Assert.DoesNotContain("private/", url);
        await Error(await pm.GetAsync(seed.Evidence(a.Id, b.File)), 403, "evidence_forbidden");
        await Error(await sup.GetAsync(url), 404, "not_found");
        using var download = await pm.GetAsync(url);
        Assert.True(download.Headers.CacheControl!.NoStore);
        Assert.Equal(a.File.ToByteArray(), await download.Content.ReadAsByteArrayAsync());
        await using var db = sql.CreateDbContext();
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE UploadSessions SET FailureCode = 'changed' WHERE FileId = {a.File}");
        await Error(await pm.GetAsync(url), 403, "evidence_forbidden");
        await Error(await pm.GetAsync(path), 403, "evidence_forbidden");
        Assert.Equal(1, photos.Reads);
    }

    [Fact]
    public async Task CreateLinkAndSplitKeepOtherPointAndProduceOneDensityPointPerConfirmedDefect()
    {
        var seed = await Setup();
        var a = await Source(seed);
        var b = await Source(seed);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var empty = await Page(pm, seed.Worklist);
        await using var versions = sql.CreateDbContext();
        Task<long> Revision(Guid id) => versions.IncidentCases.Where(c => c.Id == id)
            .Select(c => EF.Property<long>(c, "Revision")).SingleAsync();
        var beforeA = await Revision(a.Case);
        var beforeB = await Revision(b.Case);
        var key = Guid.NewGuid();
        var create = Create(a.Id, a.File);
        await Error(await Send(pm, seed, Create(a.Id, b.File), empty.ETag), 409, "source_conflict");
        var d1 = await Written(await Send(pm, seed, create, empty.ETag, key), a.Report);
        var replay = await Written(await Send(pm, seed, create, empty.ETag, key), a.Report);
        Assert.Equal(d1, replay);
        Assert.Equal(beforeA + 1, await Revision(a.Case));
        Assert.Equal(beforeB, await Revision(b.Case));
        await Error(await Send(pm, seed, Create(b.Id, b.File), empty.ETag, key), 409, "idempotency_conflict");
        await Error(await Send(pm, seed, Create(b.Id, b.File), empty.ETag), 412, "concurrency_conflict");
        await Error(await Send(pm, seed, create, d1.ETag), 409, "source_conflict");
        var linked = await Written(await Send(pm, seed, new
        {
            action = "LINK",
            sourceIds = new[] { b.Id },
            targetDefectId = d1.Id,
            reason = "Same defect",
            evidenceFileIds = new[] { b.File }
        }, d1.ETag), b.Report);
        Assert.Equal(d1.Id, linked.Id);
        var page = await Page(pm, seed.Worklist);
        Assert.Equal(linked.ETag, page.ETag);
        var single = Assert.Single(page.Body.GetProperty("items").EnumerateArray());
        Assert.Equal("HIGH", single.GetProperty("severity").GetString());
        Assert.Equal(2, single.GetProperty("sourceIds").GetArrayLength());
        Assert.Equal(6, single.GetProperty("evidenceRefs").GetArrayLength());
        var d2 = await Written(await Send(pm, seed, Create(b.Id, b.File, "SPLIT"), linked.ETag), b.Report);
        Assert.NotEqual(d1.Id, d2.Id);
        Assert.Equal(beforeA + 1, await Revision(a.Case));
        Assert.Equal(beforeB + 2, await Revision(b.Case));
        var first = await Page(pm, seed.Worklist + "&limit=1");
        var second = await Page(pm, seed.Worklist + "&limit=1&cursor=" + first.Body.GetProperty("nextCursor").GetString());
        Assert.Equal(d2.ETag, first.ETag);
        Assert.Equal(first.ETag, second.ETag);
        Assert.NotEqual(first.Body.GetProperty("items")[0].GetProperty("defectId").GetGuid(),
            second.Body.GetProperty("items")[0].GetProperty("defectId").GetGuid());
        var today = DateOnly.FromDateTime(DateTimeOffset.UtcNow.ToOffset(TimeSpan.FromHours(7)).Date);
        var density = await pm.GetFromJsonAsync<JsonElement>($"{seed.Density}?from={today:yyyy-MM-dd}&to={today.AddDays(1):yyyy-MM-dd}");
        Assert.Equal(2, density.GetProperty("distinctCount").GetInt32());
        Assert.All(density.GetProperty("points").EnumerateArray(), p => Assert.Equal(1, p.GetProperty("weight").GetInt32()));
        var past = await pm.GetFromJsonAsync<JsonElement>($"{seed.Density}?from={today.AddDays(-1):yyyy-MM-dd}&to={today:yyyy-MM-dd}");
        Assert.Equal(0, past.GetProperty("distinctCount").GetInt32());
        await using var db = sql.CreateDbContext();
        var links = await db.Set<PointDefectLink>().Where(l => l.ProjectId == seed.Project).ToArrayAsync();
        Assert.Equal(3, links.Length);
        Assert.Contains(links, l => l.PointId == a.Id && l.DefectId == d1.Id && l.EndedAt is null);
        Assert.Contains(links, l => l.PointId == b.Id && l.DefectId == d1.Id && l.EndedAt.HasValue);
        Assert.Contains(links, l => l.PointId == b.Id && l.DefectId == d2.Id && l.EndedAt is null);
        Assert.Equal(3, await db.AuditLogs.CountAsync(x => (x.EntityId == d1.Id || x.EntityId == d2.Id) &&
            x.EventType == "point_source_decided"));
        Assert.All(await db.Defects.Where(x => x.ProjectId == seed.Project).ToArrayAsync(), d => Assert.Equal(DefectStatus.Verified, d.Status));
    }

    [Fact]
    public async Task ConcurrentManagersCannotCreateTwoDefectsAndRevocationBlocksReplay()
    {
        var seed = await Setup();
        var a = await Source(seed);
        var other = await User(UserRoleCode.ProjectManager);
        await using var db = sql.CreateDbContext();
        db.Add(new ProjectMember
        {
            Id = Guid.NewGuid(),
            ProjectId = seed.Project,
            UserId = other.Id,
            RoleCode = other.RoleCode,
            Status = ProjectMemberStatus.Active,
            ValidFrom = new DateOnly(2000, 1, 1)
        });
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        using var second = await WebCookieTestClient.Login(factory, other.Email!);
        var etag = (await Page(pm, seed.Worklist)).ETag;
        var command = Create(a.Id, a.File);
        var key = Guid.NewGuid();
        var race = await Task.WhenAll(Send(pm, seed, command, etag, key), Send(second, seed, command, etag, key));
        var winner = Array.FindIndex(race, r => r.StatusCode == HttpStatusCode.OK);
        Assert.InRange(winner, 0, 1);
        await Written(race[winner], a.Report);
        await Error(race[1 - winner], 412, "concurrency_conflict");
        Assert.Equal(1, await db.Defects.CountAsync(d => d.ProjectId == seed.Project));
        Assert.Equal(1, await db.Set<PointDefectLink>().CountAsync(l => l.PointId == a.Id));
        var actor = winner == 0 ? seed.Manager.Id : other.Id;
        await db.ProjectMembers.Where(m => m.ProjectId == seed.Project && m.UserId == actor)
            .ExecuteUpdateAsync(setters => setters.SetProperty(m => m.Status, ProjectMemberStatus.Ended));
        await Error(await Send(winner == 0 ? pm : second, seed, command, etag, key), 403, "access_forbidden");
    }

    [Fact]
    public async Task WrongRouteOrProjectAndRepairInProgressCannotMoveTheSelectedSource()
    {
        var seed = await Setup();
        var foreign = await Setup();
        var a = await Source(seed);
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var otherSection = await db.RoadSectionVersions.Where(v => v.Id != seed.Section &&
            db.RoadSections.Any(r => r.Id == v.RoadSectionId && r.ProjectId == seed.Project))
            .OrderBy(v => v.Id).Select(v => v.Id).ToListAsync();
        var outside = await db.Database.SqlQuery<Guid>($"SELECT TOP(1) RoadSectionVersionId AS [Value] FROM dbo.CrewTaskRouteSections WHERE RouteId={seed.Other}").SingleAsync();
        Assert.Contains(outside, otherSection);
        var wrong = Defect.CreateFromFieldObservation(Guid.NewGuid(), seed.Project, outside, "POTHOLE", DefectSeverity.Medium, null, now, DefectStatus.Verified);
        var unrelated = Defect.CreateFromFieldObservation(Guid.NewGuid(), foreign.Project, foreign.Section, "POTHOLE", DefectSeverity.Medium, null, now, DefectStatus.Verified);
        var patch = Defect.CreateFromFieldObservation(Guid.NewGuid(), seed.Project, seed.Section, "REPAIR_PATCH",
            DefectSeverity.Low, null, now, DefectStatus.Verified);
        db.AddRange(wrong, unrelated, patch);
        await db.SaveChangesAsync();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var page = await Page(pm, seed.Worklist);
        Assert.DoesNotContain(page.Body.GetProperty("items").EnumerateArray(), i =>
            i.GetProperty("defectId").GetGuid() == wrong.Id || i.GetProperty("defectId").GetGuid() == unrelated.Id);
        var density = await pm.GetFromJsonAsync<JsonElement>($"{seed.Density}?from=2000-01-01&to=2100-01-01");
        Assert.Equal(0, density.GetProperty("distinctCount").GetInt32());
        foreach (var target in new[] { wrong.Id, unrelated.Id })
            await Error(await Send(pm, seed, new
            {
                action = "LINK",
                sourceIds = new[] { a.Id },
                targetDefectId = target,
                reason = "Same damage",
                evidenceFileIds = new[] { a.File }
            }, page.ETag), 409, "source_conflict");
        var created = await Written(await Send(pm, seed, Create(a.Id, a.File), page.ETag), a.Report);
        var road = await db.RoadSectionVersions.Where(v => v.Id == seed.Section).Select(v => v.RoadSectionId).SingleAsync();
        var obligation = RepairObligation.Create(Guid.NewGuid(), seed.Project, created.Id, RepairObligationKind.FormalRepair, true,
            RepairActualScope.Create(Guid.NewGuid(), road, "version-1", "A", 0, 10, 0, 2));
        var package = RepairPackage.Create(Guid.NewGuid(), seed.Project, created.Id, [obligation]);
        var crew = await User(UserRoleCode.RepairCrew);
        var repair = RepairItem.Propose(Guid.NewGuid(), obligation, RepairMode.FastTrack, seed.Manager.Id, seed.Manager.RoleCode, now);
        repair.Assign(crew.Id, seed.Manager.Id, seed.Manager.RoleCode, now);
        package.AddItem(repair);
        db.Add(package);
        await db.SaveChangesAsync();

        // Commit work start from another DbContext after the request enters the receipt lookup.
        var barrier = new Anh02ReceiptRevocationInterceptor(async ct =>
        {
            repair.Start(crew.Id, now);
            await db.SaveChangesAsync(ct);
        });
        await using var racingFactory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.RemoveAll<RoadGuardDbContext>();
            services.AddScoped(sp => new RoadGuardDbContext(new DbContextOptionsBuilder<RoadGuardDbContext>(
                sp.GetRequiredService<DbContextOptions<RoadGuardDbContext>>()).AddInterceptors(barrier).Options));
        });
        using var concurrent = await WebCookieTestClient.Login(racingFactory, seed.Manager.Email!);
        barrier.Armed = true;
        await Error(await Send(concurrent, seed, Create(a.Id, a.File, "SPLIT"), created.ETag), 409, "source_conflict");
        Assert.Equal(1, barrier.Calls);
        Assert.Equal(created.ETag, (await Page(concurrent, seed.Worklist)).ETag);
        Assert.Equal(created.Id, (await db.Set<PointDefectLink>().SingleAsync(l => l.PointId == a.Id)).DefectId);
    }

    [Fact]
    public async Task SourceCannotMoveWhenClaimedByANormalPlan()
    {
        var seed = await Setup();
        var point = await Source(seed);
        await using var db = sql.CreateDbContext();
        await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        if (!await db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync())
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var manager = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var page = await Page(manager, seed.Worklist);
        var original = await Written(await Send(manager, seed, Create(point.Id, point.File), page.ETag), point.Report);

        var package = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,State,CreatedAt)
            VALUES ({package},{seed.Project},{seed.Route},'APPROVED',{DateTimeOffset.UtcNow});
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId) VALUES ({seed.Project},{original.Id},{package})
            """);
        var current = await Page(manager, seed.Worklist);
        await Error(await Send(manager, seed, Create(point.Id, point.File, "SPLIT"), current.ETag), 409, "source_conflict");
        Assert.Equal(original.Id, (await db.Set<PointDefectLink>().SingleAsync(link => link.PointId == point.Id)).DefectId);
    }

    [Fact]
    public async Task NewSourceCannotBeLinkedToAClosedNormalDefect()
    {
        var seed = await Setup();
        var original = await Source(seed);
        var later = await Source(seed);
        await using var db = sql.CreateDbContext();
        await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        if (!await db.Database.SqlQueryRaw<bool>("SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairPackages') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]").SingleAsync())
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-BE-B5.schema.sql")));
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.Manager.Email!);
        var d1 = await Written(await Send(pm, seed, Create(original.Id, original.File),
            (await Page(pm, seed.Worklist)).ETag), original.Report);
        var package = Guid.NewGuid();
        var task = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTasks (Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope)
            VALUES ({task},{seed.Project},{seed.Route},'NORMAL','DRAFT',{now.AddDays(1)},{now},{seed.Manager.Id},N'[]',N'[]');
            INSERT dbo.NormalRepairPackages (Id,ProjectId,RouteId,TaskId,State,CreatedAt,ClosedAt,ClosedBy)
            VALUES ({package},{seed.Project},{seed.Route},{task},'CLOSED',{now},{now},{seed.Manager.Id});
            INSERT dbo.NormalRepairClaims (ProjectId,DefectId,PackageId,ReleasedAt) VALUES ({seed.Project},{d1.Id},{package},{now})
            """);
        var body = new
        {
            action = "LINK",
            sourceIds = new[] { later.Id },
            targetDefectId = d1.Id,
            reason = "Same area",
            evidenceFileIds = new[] { later.File }
        };
        await Error(await Send(pm, seed, body, (await Page(pm, seed.Worklist)).ETag), 409, "repaired_defect_requires_recurrence_review");
        Assert.False(await db.Set<PointDefectLink>().AnyAsync(x => x.PointId == later.Id));
    }

    private static async Task<(Guid Id, string ETag)> Written(HttpResponseMessage response, Guid affected)
    {
        using (response)
        {
            Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
            var body = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(affected, Assert.Single(body.GetProperty("affectedReportIds").EnumerateArray()).GetGuid());
            Assert.Equal($"\"{body.GetProperty("version").GetString()}\"", response.Headers.ETag!.ToString());
            return (body.GetProperty("defectId").GetGuid(), response.Headers.ETag.ToString());
        }
    }

    private sealed record Field(Guid Id, Guid File, Guid Report, Guid Case);

    private async Task<Field> Source(Seed seed)
    {
        var reporter = await User(UserRoleCode.Reporter);
        var crew = await User(UserRoleCode.RepairCrew);
        var task = Guid.NewGuid();
        await using var db = sql.CreateDbContext();
        var now = DateTimeOffset.UtcNow;
        var photos = new List<UploadSession>();
        for (var i = 0; i < 4; i++)
        {
            var file = Guid.NewGuid();
            var uploader = i == 0 ? reporter.Id : crew.Id;
            var stored = StoredFile.Create(file, $"private/{file:N}", "photo.jpg", "image/jpeg", 16, new string('a', 64), uploader, now, null);
            var upload = UploadSession.Create(Guid.NewGuid(), file, uploader, stored.StorageUri, i == 0 ? "REPORT_PHOTO" : "BEFORE",
                stored.MimeType, stored.SizeBytes, stored.Checksum, 8388608, now.AddHours(1));
            upload.StartUploading("fixture", now);
            db.AddRange(stored, upload, i == 0 ? FileScope.CreatePrivate(Guid.NewGuid(), file, uploader, now) :
                FileScope.Create(Guid.NewGuid(), file, seed.Project, task, uploader, "BEFORE", now));
            photos.Add(upload);
        }
        await db.SaveChangesAsync();
        foreach (var upload in photos) upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
        await db.SaveChangesAsync();
        foreach (var upload in photos) upload.MarkVerified();
        await db.SaveChangesAsync();
        var anchor = VerifiedEvidenceReference.Create(Guid.NewGuid(), photos[0].FileId, Convert.ToBase64String(photos[0].RowVersion), reporter.Id);
        var report = Report.Create(Guid.NewGuid(), reporter.Id, "Damage", now, [anchor]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        incident.Triage(seed.Project, CaseVerificationMethod.Field, "Inspect", now);
        db.AddRange(report, incident, new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var id = await B4VerificationSchema.SeedFieldAsync(sql, seed.Project, seed.Route, seed.Section, incident.Id, report.Id,
            report.OriginalEvidence.Single().Id, photos.Skip(1).Select(p => p.FileId).ToArray(), 10.77m, 106.701m);
        return new(id, photos[1].FileId, report.Id, incident.Id);
    }

    private sealed record Seed(ApplicationUser Manager, Guid Project, Guid Route, Guid Other, Guid Section)
    {
        public string Root => $"/api/v1/projects/{Project}";
        public string Worklist => $"{Root}/defects/worklist?routeId={Route}";
        public string Decisions => $"{Root}/routes/{Route}/source-decisions";
        public string Density => $"{Root}/routes/{Route}/density";
        public string Evidence(Guid point, Guid file) => $"{Root}/evidence/{file}?sourceId={point}";
    }

    private async Task<Seed> Setup()
    {
        await using var db = sql.CreateDbContext();
        await B4VerificationSchema.EnsureAsync(sql);
        await CrewTaskRouteTestData.InstallSchema(db);
        await FixedDefectCatalogFixture.SeedAsync(db);
        var manager = await User(UserRoleCode.ProjectManager);
        var project = Project.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), "Worklist", null, 32648, null, null, DateTimeOffset.UtcNow);
        db.AddRange(project, ProjectMember.CreatePrimaryProjectManager(Guid.NewGuid(), project.Id, manager.Id, new DateOnly(2000, 1, 1)));
        await db.SaveChangesAsync();
        var route = Guid.NewGuid();
        var other = Guid.NewGuid();
        var sections = await CrewTaskRouteTestData.SeedSections(db, project.Id);
        await CrewTaskRouteTestData.SeedRoute(db, project.Id, route, "geometry-1", sections);
        await CrewTaskRouteTestData.SeedRoute(db, project.Id, other, "geometry-2", await CrewTaskRouteTestData.SeedSections(db, project.Id));
        return new(manager, project.Id, route, other, sections[0].VersionId);
    }

    private Task<ApplicationUser> User(UserRoleCode role) => sql.CreateUserAsync($"worklist-{Guid.NewGuid():N}", "Current1!", role);

    private static object Create(Guid source, Guid file, string action = "CREATE") => new
    {
        action,
        sourceIds = new[] { source },
        targetDefectId = (Guid?)null,
        reason = "Confirmed by Crew",
        evidenceFileIds = new[] { file },
        classification = new { defectTypeCode = "POTHOLE", severity = "HIGH" }
    };

    private static async Task<HttpResponseMessage> Send(HttpClient client, Seed seed, object body, string? etag, Guid? key = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, seed.Decisions) { Content = JsonContent.Create(body) };
        if (etag != null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        request.Headers.Add("Idempotency-Key", (key ?? Guid.NewGuid()).ToString());
        return await client.SendAsync(request);
    }

    private static async Task<(JsonElement Body, string ETag)> Page(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync());
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        var etag = response.Headers.ETag!.ToString();
        Assert.Equal($"\"{body.GetProperty("version").GetString()}\"", etag);
        return (body, etag);
    }

    private static async Task Error(HttpResponseMessage response, int expected, string code)
    {
        using (response)
        {
            Assert.Equal((HttpStatusCode)expected, response.StatusCode);
            var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
            Assert.Equal(code, problem.GetProperty("code").GetString());
        }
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
