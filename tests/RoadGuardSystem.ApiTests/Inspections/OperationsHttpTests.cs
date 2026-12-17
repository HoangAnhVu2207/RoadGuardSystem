using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Surveys;
using RoadGuardSystem.BusinessObjects.Devices;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.BusinessObjects.Warranties;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class OperationsHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task WebOperationsSearchPagesAndPortfolioUseAuthorizedStoredFacts()
    {
        await using var db = sql.CreateDbContext();
        var seed = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var foreign = await new CrewCaptureAdmissionHttpTests(sql).SeedAsync(db);
        var supervisor = await sql.CreateUserAsync($"ops-sup-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Supervisor);
        await InstallSchemaAsync(db, "RC4-BE-B4.schema.sql");
        await InstallSchemaAsync(db, "RC4-BE-B5.schema.sql");
        await InstallSchemaAsync(db, "RC4-ROUTE-SETUP.schema.sql");

        var now = DateTimeOffset.UtcNow;
        var firstRoute = await db.Database.SqlQuery<Guid>($"""
            SELECT RouteId AS [Value] FROM dbo.CrewTasks WHERE Id={seed.Task}
            """).SingleAsync();
        var road = RoadSection.Create(Guid.NewGuid(), seed.Project, "OPS-A", "Đường Đèo Mẫu");
        var version = RoadSectionVersion.Create(Guid.NewGuid(), road.Id, 1, true,
            new LineString([new(500000, 1100000), new(500100, 1100000)]) { SRID = 32648 }, now, "Operations fixture");
        var type = DefectType.Create("OPS-" + Guid.NewGuid().ToString("N"), "Mặt đường đứt");
        var defect = Defect.Create(Guid.NewGuid(), seed.Project, version.Id, null, type.Code, null, DefectSeverity.High,
            DefectStatus.Verified, new Point(106.7, 10.77) { SRID = 4326 }, now);
        db.AddRange(road, version, type, defect);
        await db.SaveChangesAsync();

        var sharedRoute = Guid.NewGuid();
        await CrewTaskRouteTestData.InsertSection(db, seed.Project, firstRoute, 0, (road.Id, version.Id));
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, sharedRoute, "r4-operations", [(road.Id, version.Id)]);
        var finalRoute = Guid.NewGuid();
        var finalRoad = RoadSection.Create(Guid.NewGuid(), seed.Project, "OPS-Z", "Ngõ Cuối Trang");
        var finalVersion = RoadSectionVersion.Create(Guid.NewGuid(), finalRoad.Id, 1, true,
            new LineString([new(500000, 1100000), new(500100, 1100000)]) { SRID = 32648 }, now, "Operations fixture");
        db.AddRange(finalRoad, finalVersion);
        await db.SaveChangesAsync();
        await CrewTaskRouteTestData.SeedRoute(db, seed.Project, finalRoute, "operations-final", [(finalRoad.Id, finalVersion.Id)]);

        var extra = Guid.NewGuid();
        var final = Guid.NewGuid();
        var pending = Guid.NewGuid();
        var accepted = Guid.NewGuid();
        var package = Guid.NewGuid();
        var revision = Guid.NewGuid();
        const string observationJson = """{"code":"Stored-observation"}""";
        const string repairJson = """{"code":"Stored-repair"}""";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTasks(Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                AssignmentId,CrewId,RevisionId,AssignedAt)
            SELECT {extra},ProjectId,{sharedRoute},'SURVEY','OFFERED',{now.AddHours(1)},CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                {Guid.NewGuid()},CrewId,RevisionId,AssignedAt FROM dbo.CrewTasks WHERE Id={seed.Task};
            INSERT dbo.CrewTasks(Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                AssignmentId,CrewId,RevisionId,AssignedAt)
            SELECT {final},ProjectId,{finalRoute},'SURVEY','OFFERED',{now.AddHours(2)},CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                {Guid.NewGuid()},CrewId,RevisionId,AssignedAt FROM dbo.CrewTasks WHERE Id={seed.Task};

            INSERT dbo.CrewTaskResults(Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,Kind,ResultJson,State,ReceivedAt)
            SELECT {pending},ProjectId,Id,AssignmentId,Round,{Guid.NewGuid()},{new string('a', 64)},{defect.Id},'OBSERVATION',
                {observationJson},'PENDING_PM',{now} FROM dbo.CrewTasks WHERE Id={seed.Task};
            INSERT dbo.CrewTaskResults(Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,Kind,ResultJson,State,ReceivedAt)
            SELECT {accepted},ProjectId,Id,AssignmentId,Round,{Guid.NewGuid()},{new string('b', 64)},{defect.Id},'FAST_TRACK',
                {repairJson},'ACCEPTED',{now.AddMinutes(1)} FROM dbo.CrewTasks WHERE Id={extra};

            INSERT dbo.NormalRepairPackages(Id,ProjectId,RouteId,TaskId,State,CreatedAt,ClosedAt,ClosedBy)
                VALUES({package},{seed.Project},{firstRoute},{seed.Task},'CLOSED',{now.AddHours(-1)},{now},{supervisor.Id});
            INSERT dbo.NormalRepairPlanRevisions(Id,PackageId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
                SELECT {revision},{package},'APPROVED',r.GeometryVersion,N'[]',t.CreatedBy,{now.AddHours(-1)}
                FROM dbo.CrewTaskRoutes r JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.RouteId=r.Id
                WHERE t.Id={seed.Task};
            INSERT dbo.NormalRepairPlanItems(RevisionId,PackageId,DefectId,RoadSectionVersionId,Method,CheckIds,Decision)
                VALUES({revision},{package},{defect.Id},{version.Id},N'Patch',N'["clean"]','PASS');
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={revision} WHERE Id={package};
            """);

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, seed.ManagerEmail);
        using var outsider = await WebCookieTestClient.Login(factory, foreign.ManagerEmail);
        using var sup = await WebCookieTestClient.Login(factory, supervisor.Email!);
        await InstallSchemaAsync(db, "RC4-BE-B6.schema.sql");
        await InstallSchemaAsync(db, "RC4-PM13-Codes.sql");
        var root = $"/api/v1/projects/{seed.Project}/operations";
        await Read(pm, $"{root}/tasks?sort=invalid", HttpStatusCode.BadRequest);
        await Read(pm, $"{root}/packages?queue=invalid", HttpStatusCode.BadRequest);
        var sorted = await Read(pm, $"{root}/tasks?sort=dueAtDesc&limit=2");
        Assert.Equal(new[] { final, extra }, Items(sorted).Select(row => row.GetProperty("taskId").GetGuid()).ToArray());
        var sortedCursor = Uri.EscapeDataString(sorted.GetProperty("nextCursor").GetString()!);
        await Read(pm, $"{root}/tasks?sort=codeDesc&limit=2&cursor={sortedCursor}", HttpStatusCode.BadRequest);
        Assert.Equal(seed.Task, Assert.Single(Items(await Read(pm, $"{root}/tasks?sort=dueAtDesc&limit=2&cursor={sortedCursor}"))).GetProperty("taskId").GetGuid());
        Assert.Empty(Items(await Read(sup, $"{root}/packages?queue=pendingApproval")));
        foreach (var path in new[] { "tasks", "results", "packages", "defects" })
        {
            var rows = Items(await Read(pm, $"{root}/{path}?sort=codeDesc"));
            var codes = rows.Select(row => row.GetProperty(path[..^1] + "Code").GetString()).ToArray();
            Assert.NotEmpty(codes);
            Assert.Equal(codes.OrderDescending(StringComparer.Ordinal), codes);
        }
        Assert.Equal(accepted, Items(await Read(pm, $"{root}/results?sort=receivedAtDesc"))[0].GetProperty("resultId").GetGuid());
        Assert.NotEmpty(Items(await Read(pm, $"{root}/results?sort=acceptedAtDesc")));
        Assert.NotEmpty(Items(await Read(pm, $"{root}/packages?sort=submittedAtAsc")));
        Assert.NotEmpty(Items(await Read(pm, $"{root}/routes?sort=nameAsc")));
        Assert.NotEmpty(Items(await Read(pm, $"{root}/defects?sort=severityDesc")));
        Assert.NotEmpty(Items(await Read(pm, $"{root}/defects?sort=fromMAsc&routeId={sharedRoute}")));
        var page1 = await Read(pm, $"{root}/tasks?limit=2");
        Assert.Equal(new[] { seed.Task, extra }, Items(page1).Select(row => row.GetProperty("taskId").GetGuid()).ToArray());
        Assert.Equal("OVERDUE", Items(page1)[0].GetProperty("priority").GetString());
        var cursor = Uri.EscapeDataString(page1.GetProperty("nextCursor").GetString()!);
        var page2 = await Read(pm, $"{root}/tasks?limit=2&cursor={cursor}");
        Assert.Equal(final, Assert.Single(Items(page2)).GetProperty("taskId").GetGuid());
        Assert.Equal(page1.GetProperty("asOf").GetDateTimeOffset(), page2.GetProperty("asOf").GetDateTimeOffset());
        Assert.Equal(final, Assert.Single(Items(await Read(pm, $"{root}/tasks?limit=2&search=ngo%20cuoi%20trang")))
            .GetProperty("taskId").GetGuid());
        await Read(pm, $"{root}/tasks?limit=2&search=changed&cursor={cursor}", HttpStatusCode.BadRequest);
        await Read(sup, $"{root}/tasks?limit=2&cursor={cursor}", HttpStatusCode.BadRequest);
        await Read(outsider, $"{root}/tasks?limit=2", HttpStatusCode.Forbidden);

        var locked = Items(await Read(pm, $"{root}/routes?locked=true&search=duong%20deo"));
        var shared = Assert.Single(locked.Where(row => row.GetProperty("routeId").GetGuid() == sharedRoute));
        var hold = Assert.Single(shared.GetProperty("holds").EnumerateArray());
        Assert.Equal(seed.Task, hold.GetProperty("taskId").GetGuid());
        Assert.Equal(road.Id, Assert.Single(hold.GetProperty("sharedRoadSectionIds").EnumerateArray()).GetGuid());

        var foundDefect = Assert.Single(Items(await Read(pm,
            $"{root}/defects?routeId={sharedRoute}&roadSectionId={road.Id}&severity=HIGH&search=mat%20duong%20dut")));
        Assert.Equal(defect.Id, foundDefect.GetProperty("defectId").GetGuid());
        Assert.Equal(106.7, foundDefect.GetProperty("coordinates")[0].GetDouble());

        var foundPackage = Assert.Single(Items(await Read(pm,
            $"{root}/packages?state=CLOSED&routeId={firstRoute}&fromM=20&toM=80&search={defect.Id}")));
        Assert.Equal(package, foundPackage.GetProperty("packageId").GetGuid());
        Assert.Equal(revision, foundPackage.GetProperty("planRevisionId").GetGuid());
        Assert.Equal(1, foundPackage.GetProperty("revision").GetInt32());

        var foundResult = Assert.Single(Items(await Read(pm, $"{root}/results?canReview=true")));
        Assert.Equal(pending, foundResult.GetProperty("resultId").GetGuid());
        Assert.Equal("PENDING_PM", foundResult.GetProperty("state").GetString());
        Assert.Equal(foundDefect.GetProperty("defectCode").GetString(), foundResult.GetProperty("defectCode").GetString());
        Assert.Equal("HIGH", foundResult.GetProperty("severity").GetString());
        Assert.Equal(1, foundPackage.GetProperty("normalCount").GetInt32());
        Assert.Equal(0, foundPackage.GetProperty("fastTrackCount").GetInt32());
        Assert.Equal(road.Name, foundPackage.GetProperty("routeName").GetString());
        Assert.Equal(JsonValueKind.Null, foundDefect.GetProperty("previewEvidence").ValueKind);
        var photo = await CrewCaptureAdmissionHttpTests.SeedUploadProofAsync(db, seed, seed.Capture, UploadSessionStatus.Verified);
        var evidenceJson = JsonSerializer.Serialize(new { evidenceRefs = new[] { new { fileId = photo.FileId, sourceId = seed.Capture.OriginId } } });
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET ResultJson={evidenceJson} WHERE Id={pending}");
        foreach (var endpoint in new[] { "tasks", "defects", "packages", "priorities" })
        {
            var preview = Items(await Read(pm, $"{root}/{endpoint}"))[0].GetProperty("previewEvidence");
            Assert.Equal(photo.FileId, preview.GetProperty("fileId").GetGuid());
            Assert.Equal(seed.Capture.OriginId, preview.GetProperty("sourceId").GetGuid());
        }
        Assert.Equal(JsonValueKind.Null, Items(await Read(sup, $"{root}/defects"))[0].GetProperty("previewEvidence").ValueKind);
        var visibleToSup = Assert.Single(Items(await Read(sup, $"{root}/results")));
        Assert.Equal(accepted, visibleToSup.GetProperty("resultId").GetGuid());
        Assert.False(visibleToSup.GetProperty("canReview").GetBoolean());

        var pilot = await sql.CreateUserAsync($"ops-pilot-{Guid.NewGuid():N}", "Current1!", UserRoleCode.DroneOperator);
        var mission = Guid.NewGuid();
        const string snapshot = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneMissions(Id,ProjectId,RouteId,OperatorId,State,Snapshot,AssignedAt,DueAt)
            VALUES({mission},{seed.Project},{firstRoute},{pilot.Id},'OFFERED',{snapshot},{now},{now.AddMinutes(90)});
            """);
        var holderCode = Items(page1)[0].GetProperty("taskCode").GetString();
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}$", holderCode!);
        Assert.Equal(holderCode, shared.GetProperty("heldByTaskCode").GetString());
        Assert.Equal(holderCode, hold.GetProperty("taskCode").GetString());
        foreach (var (path, item, key) in new[]
        {
            ("tasks", Assert.Single(Items(page2)), "task"),
            ("defects", foundDefect, "defect"),
            ("results", foundResult, "result"),
            ("packages", foundPackage, "package")
        })
        {
            var code = item.GetProperty(key + "Code").GetString()!;
            Assert.Matches("^[A-HJ-NP-Z2-9]{5}$", code);
            var matches = Items(await Read(pm, $"{root}/{path}?limit=2&search=%20{code.ToLowerInvariant()}%20"));
            Assert.Equal(item.GetProperty(key + "Id").GetGuid(), Assert.Single(matches).GetProperty(key + "Id").GetGuid());
        }
        var summary = await Read(pm, "/api/v1/projects/operations/summary");
        Assert.Equal(1, summary.GetProperty("totals").GetProperty("projects").GetInt64());
        Assert.Equal(3, summary.GetProperty("totals").GetProperty("openCrewTasks").GetInt64());
        Assert.Equal(0, summary.GetProperty("totals").GetProperty("openPackages").GetInt64());
        var totals = summary.GetProperty("totals");
        var pmCounts = totals.GetProperty("pm");
        Assert.Equal(1, pmCounts.GetProperty("verifiedDefects").GetInt64());
        Assert.Equal(1, pmCounts.GetProperty("pendingResults").GetInt64());
        Assert.Equal(0, pmCounts.GetProperty("verificationCases").GetInt64());
        Assert.Equal(0, pmCounts.GetProperty("returnedPackages").GetInt64());
        Assert.Equal(1, pmCounts.GetProperty("acceptedCrews").GetInt64());
        Assert.Equal(0, pmCounts.GetProperty("submittedCrews").GetInt64());
        Assert.Equal(1, pmCounts.GetProperty("missions").GetInt64());
        Assert.Equal(0, pmCounts.GetProperty("completeMissions").GetInt64());
        var project = Assert.Single(summary.GetProperty("projects").EnumerateArray());
        Assert.Equal(pmCounts.GetRawText(), project.GetProperty("pm").GetRawText());
        var map = project.GetProperty("mapRoutes").EnumerateArray();
        Assert.Equal(106.7, Assert.Single(map.Where(r => r.GetProperty("routeId").GetGuid() == sharedRoute))
            .GetProperty("start")[0].GetDouble());
        Assert.Empty(project.GetProperty("warranties").EnumerateArray());
        var supTotals = (await Read(sup, $"/api/v1/projects/operations/summary?projectIds={seed.Project}")).GetProperty("totals");
        Assert.False(supTotals.TryGetProperty("pm", out var hidden) && hidden.ValueKind != JsonValueKind.Null);
        Assert.Equal(0, supTotals.GetProperty("supervisor").GetProperty("pendingAcceptance").GetInt64());
        await Read(pm, $"/api/v1/projects/operations/summary?projectIds={foreign.Project}", HttpStatusCode.Forbidden);
        var range = $"from={Iso(now.AddHours(-2))}&to={Iso(now.AddHours(2))}";
        var schedule = Items(await Read(pm, $"/api/v1/projects/operations/schedule?{range}"));
        Assert.Equal(new[] { seed.Task, extra, mission }, schedule.Select(row => row.GetProperty("targetId").GetGuid()).ToArray());
        var firstSchedule = await Read(pm, $"{root}/schedule?{range}&limit=2");
        Assert.Equal(3, firstSchedule.GetProperty("dayCounts").EnumerateArray().Sum(x => x.GetProperty("count").GetInt32()));
        Assert.Equal(Items(page1)[0].GetProperty("crewId").GetGuid(), schedule[0].GetProperty("crewId").GetGuid());
        Assert.Equal(Items(page1)[0].GetProperty("crewName").GetString(), schedule[0].GetProperty("crewName").GetString());
        Assert.False(string.IsNullOrWhiteSpace(schedule[0].GetProperty("title").GetString()));
        var scheduleCursor = Uri.EscapeDataString(firstSchedule.GetProperty("nextCursor").GetString()!);
        var nextSchedule = await Read(pm, $"{root}/schedule?{range}&limit=2&cursor={scheduleCursor}");
        Assert.Equal(mission, Assert.Single(Items(nextSchedule)).GetProperty("missionId").GetGuid());
        Assert.Equal(mission, schedule[2].GetProperty("missionId").GetGuid());
        Assert.Equal(pilot.Id, schedule[2].GetProperty("operatorId").GetGuid());
        Assert.Equal(holderCode, schedule[0].GetProperty("taskCode").GetString());
        Assert.Matches("^[A-HJ-NP-Z2-9]{5}$", schedule[2].GetProperty("missionCode").GetString()!);
        var detailRoot = $"/api/v1/projects/{seed.Project}";
        var taskDetail = await Read(pm, $"{detailRoot}/crew-tasks/{seed.Task}");
        Assert.Equal(1, taskDetail.GetProperty("policyRevisionNo").GetInt32());
        Assert.Equal(schedule[0].GetProperty("title").GetString(), taskDetail.GetProperty("title").GetString());
        Assert.Equal(schedule[0].GetProperty("crewName").GetString(), taskDetail.GetProperty("crewName").GetString());
        var defectDetail = await Read(pm, $"{detailRoot}/defects/{defect.Id}");
        Assert.Equal(foundDefect.GetProperty("defectCode").GetString(), defectDetail.GetProperty("defectCode").GetString());
        var packageDetail = await Read(pm, $"{detailRoot}/repair-packages/{package}");
        Assert.Equal(foundPackage.GetProperty("packageCode").GetString(), packageDetail.GetProperty("packageCode").GetString());
        var resultDetail = Assert.Single(Items(await Read(pm, $"{detailRoot}/results?taskId={seed.Task}")));
        Assert.Equal(foundResult.GetProperty("resultCode").GetString(), resultDetail.GetProperty("resultCode").GetString());
        Assert.DoesNotContain(Items(await Read(sup, $"{root}/schedule?{range}")),
            item => item.GetProperty("sourceKind").GetString() == "DRONE_MISSION");
        Assert.Equal(schedule.Length, Items(await Read(pm, $"{root}/schedule?{range}")).Length);
        await Read(pm, "/api/v1/projects/operations/priorities");
        await Read(pm, $"{root}/schedule", HttpStatusCode.BadRequest);
        Assert.Empty(Items(await Read(pm, $"{root}/defects?segmentId={Guid.NewGuid()}")));
        var priorities = Items(await Read(pm, $"{root}/priorities"));
        Assert.Equal(seed.Task, priorities[0].GetProperty("targetId").GetGuid());
        Assert.Contains(priorities, row => row.GetProperty("id").GetGuid() == pending);

        var filtered = await Read(pm, $"/api/v1/projects/operations/summary?{range}");
        Assert.Equal(0, filtered.GetProperty("totals").GetProperty("pm").GetProperty("acceptedCrews").GetInt64());
        await Read(pm, $"/api/v1/projects/operations/summary?from={Iso(now)}&to={Iso(now)}", HttpStatusCode.BadRequest);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE other SET State='ACCEPTED', AcceptedAt=t.AcceptedAt,DeviceRegistrationId=t.DeviceRegistrationId,
                DeviceId=t.DeviceId,SnapshotId=NEWID(),TimeAnchorId=NEWID()
            FROM dbo.CrewTasks other JOIN dbo.CrewTasks t ON t.Id={seed.Task} WHERE other.Id={extra};
            UPDATE dbo.CrewTasks SET State='COMPLETED',Timing={snapshot} WHERE Id={seed.Task};
            """);
        var partial = (await Read(pm, "/api/v1/projects/operations/summary")).GetProperty("totals").GetProperty("pm");
        Assert.Equal(1, partial.GetProperty("acceptedCrews").GetInt64());
        Assert.Equal(0, partial.GetProperty("submittedCrews").GetInt64());
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTasks SET State='COMPLETED',Timing={snapshot} WHERE Id={extra}");
        var complete = (await Read(pm, "/api/v1/projects/operations/summary")).GetProperty("totals").GetProperty("pm");
        Assert.Equal(1, complete.GetProperty("submittedCrews").GetInt64());

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPackages SET State='SUBMITTED',TaskId=NULL,ClosedBy=NULL,ClosedAt=NULL WHERE Id={package};
            UPDATE dbo.NormalRepairPlanRevisions SET State='SUBMITTED' WHERE Id={revision};
            """);
        var supUrl = $"/api/v1/projects/operations/summary?projectIds={seed.Project}";
        var firstReview = (await Read(sup, supUrl)).GetProperty("totals").GetProperty("supervisor");
        Assert.Equal(1, firstReview.GetProperty("pendingApproval").GetInt64());
        Assert.Equal(1, firstReview.GetProperty("newPlans").GetInt64());
        Assert.Single(Items(await Read(sup, $"{root}/packages?queue=newPlans")));
        Assert.Single(Items(await Read(sup, $"{root}/packages?queue=pendingApproval")));
        Assert.Empty(Items(await Read(sup, $"{root}/packages?queue=resubmittedPlans")));
        var nextRevision = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPlanRevisions SET State='RETURNED' WHERE Id={revision};
            INSERT dbo.NormalRepairPlanRevisions(Id,PackageId,PreviousRevisionId,State,GeometryVersion,FastTrackResultIds,SubmittedBy,SubmittedAt)
            SELECT {nextRevision},PackageId,Id,'SUBMITTED',GeometryVersion,FastTrackResultIds,SubmittedBy,{now}
            FROM dbo.NormalRepairPlanRevisions WHERE Id={revision};
            UPDATE dbo.NormalRepairPackages SET CurrentRevisionId={nextRevision} WHERE Id={package};
            """);
        var resubmitted = (await Read(sup, supUrl)).GetProperty("totals").GetProperty("supervisor");
        Assert.Equal(1, resubmitted.GetProperty("resubmittedPlans").GetInt64());
        Assert.Equal(0, resubmitted.GetProperty("newPlans").GetInt64());
        Assert.Empty(Items(await Read(sup, $"{root}/packages?queue=newPlans")));
        Assert.Empty(Items(await Read(sup, $"{root}/packages?queue=pendingAcceptance")));
        Assert.Single(Items(await Read(sup, $"{root}/packages?queue=resubmittedPlans")));
        await CheckFlightProgress(db, pm, seed.Project, mission, pilot.Id, road.Id, finalRoad.Id);
        await CheckCaseCount(db, pm, seed.Project, version.Id);
        await Read(outsider, $"{root}/schedule?{range}", HttpStatusCode.Forbidden);
        await db.ProjectMembers.Where(row => row.ProjectId == seed.Project && row.RoleCode == UserRoleCode.ProjectManager)
            .ExecuteUpdateAsync(set => set.SetProperty(row => row.Status, ProjectMemberStatus.Ended));
        await Read(pm, $"{root}/tasks?limit=2&cursor={cursor}", HttpStatusCode.Forbidden);
    }

    private async Task CheckCaseCount(RoadGuardDbContext db, HttpClient pm, Guid project, Guid sectionVersion)
    {
        var owner = await sql.CreateUserAsync($"ops-reporter-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var now = DateTimeOffset.UtcNow;
        var reports = new List<Report>();
        foreach (var label in new[] { "A", "B" })
        {
            var photo = StoredFile.Create(Guid.NewGuid(), "ops/" + Guid.NewGuid(), "report.jpg", "image/jpeg", 4,
                new string('c', 64), owner.Id, now, null);
            var report = Report.Create(Guid.NewGuid(), owner.Id, label, now,
                [VerifiedEvidenceReference.Create(Guid.NewGuid(), photo.Id, "fixture-version", owner.Id)]);
            db.AddRange(photo, FileScope.CreatePrivate(Guid.NewGuid(), photo.Id, owner.Id, now), report);
            reports.Add(report);
        }
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), reports[0].Id, now);
        incident.AssignProject(project, "Inspect road", now);
        incident.MarkAwaitingEvidence("Needs photos", now);
        db.Add(incident);
        foreach (var report in reports)
            db.Add(new HuyCaseReportLink { Id = Guid.NewGuid(), ReportId = report.Id, CaseId = incident.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var ids = JsonSerializer.Serialize(reports.Select(r => r.Id));
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.IncidentCases SET ActiveReportIdsJson={ids},Revision=Revision+1 WHERE Id={incident.Id}");
        foreach (var report in reports)
            db.Add(new ReporterVerificationPoint
            {
                Id = Guid.NewGuid(),
                ProjectId = project,
                CaseId = incident.Id,
                ReportId = report.Id,
                RoadSectionVersionId = sectionVersion,
                EvidenceId = report.OriginalEvidence.Single().Id,
                ReportVersion = "fixture-version",
                CreatedAt = now,
                Latitude = 10.77m,
                Longitude = 106.7m,
                AccuracyMeters = 2m
            });
        await db.SaveChangesAsync();
        var counts = (await Read(pm, "/api/v1/projects/operations/summary")).GetProperty("totals").GetProperty("pm");
        Assert.Equal(1, counts.GetProperty("verificationCases").GetInt64());
    }

    private static async Task CheckFlightProgress(RoadGuardDbContext db, HttpClient pm, Guid project,
        Guid mission, Guid pilot, Guid first, Guid last)
    {
        var now = DateTimeOffset.UtcNow;
        var day = new DateOnly(2026, 1, 1);
        var drone = DroneDevice.Create(Guid.NewGuid(), Guid.NewGuid().ToString("N"), DroneDeviceStatus.Active, "Portfolio");
        db.Add(drone);
        foreach (var road in new[] { first, last })
            db.Add(Warranty.Create(Guid.NewGuid(), project, road, null, day, day, day.AddYears(road == first ? 1 : 2),
                null, WarrantyScope.RoadSection, null, null, WarrantyStatus.Active));
        await db.SaveChangesAsync();

        var legs = new[] { ("A", 0, 3000), ("B", 0, 3000), ("A", 3000, 4000) }
            .Select(x => new { legId = Guid.NewGuid(), stripId = x.Item1, fromM = x.Item2, toM = x.Item3 }).ToArray();
        var cells = legs.Select(l => new { sectionId = first, segmentId = Guid.NewGuid(), l.stripId, range = new { l.fromM, l.toM } }).ToArray();
        var plan = JsonSerializer.Serialize(new { legs, cells });
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.DroneMissions SET State='ACCEPTED',DroneId={drone.Id},Snapshot={plan},FirstSubmittedAt={now}
            WHERE Id={mission}
            """);
        async Task Check(long expected, bool scoped = false)
        {
            var url = "/api/v1/projects/operations/summary";
            var summary = await Read(pm, scoped ? url + $"?projectIds={project}" : url);
            var counts = summary.GetProperty("totals").GetProperty("pm");
            Assert.Equal(1, counts.GetProperty("missions").GetInt64());
            Assert.Equal(expected, counts.GetProperty("completeMissions").GetInt64());
            var warranties = Assert.Single(summary.GetProperty("projects").EnumerateArray()).GetProperty("warranties").EnumerateArray();
            Assert.Equal(new[] { "2027-01-01", "2028-01-01" }, warranties.OrderBy(w => w.GetProperty("warrantyEndDate").GetString())
                .Select(w => w.GetProperty("warrantyEndDate").GetString()));
        }

        await Check(0);
        await Check(0, scoped: true);
        foreach (var i in new[] { 0, 1, 2 })
        {
            var clip = Guid.NewGuid();
            var file = await B6DroneMissionHttpTests.SeedVideo(db, project, mission, pilot, "abc"[i].ToString());
            var flown = JsonSerializer.Serialize(new[] { cells[i].range });
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneMissionClips(Id,MissionId,LegId,VideoFileId,Generation,IsCurrent,State,Flown,VideoSha256,CreatedAt)
                VALUES({clip},{mission},{legs[i].legId},{file},1,1,'PASSED',{flown},{new string("abc"[i], 64)},{now});
                """);
            if (i == 0) await Check(0);
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT dbo.DroneStripConfirmations(Id,ClipId,SectionId,SegmentId,StripId,FromM,ToM,ActorId,ConfirmedAt)
                VALUES(NEWID(),{clip},{first},{cells[i].segmentId},{legs[i].stripId},{legs[i].fromM},{legs[i].toM},{pilot},{now});
                """);
            if (i == 1) await Check(0);
        }
        await Check(1);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.DroneMissionClips SET IsCurrent=0 WHERE MissionId={mission} AND LegId={legs[0].legId}");
        await Check(0);
    }

    private static Task<int> InstallSchemaAsync(RoadGuardDbContext db, string schema) =>
        db.Database.ExecuteSqlRawAsync(File.ReadAllText(CrewTaskRouteTestData.SchemaPath(schema)));

    private static string Iso(DateTimeOffset instant) => Uri.EscapeDataString(instant.ToString("O", CultureInfo.InvariantCulture));

    private static JsonElement[] Items(JsonElement page) => page.GetProperty("items").EnumerateArray().ToArray();

    private static async Task<JsonElement> Read(HttpClient client, string url, HttpStatusCode expected = HttpStatusCode.OK)
    {
        using var response = await client.GetAsync(url);
        Assert.True(response.StatusCode == expected, $"{url} expected {expected}, got {response.StatusCode}: {await response.Content.ReadAsStringAsync()}");
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
