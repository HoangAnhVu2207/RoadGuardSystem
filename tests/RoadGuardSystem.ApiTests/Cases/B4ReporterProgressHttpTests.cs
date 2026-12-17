using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.ApiTests.Offline;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Cases;

public sealed class B4ReporterProgressHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task FastTrackFieldReviewRemainsPrivateUntilSupervisorConfirmsTheBatch()
    {
        await B4VerificationSchema.EnsureAsync(sql);
        await using var db = sql.CreateDbContext();
        foreach (var schema in new[] { "B1.schema", "B2.routes", "B2.schema", "B3.schema", "B5.schema" })
            await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath($"RC4-BE-{schema}.sql")));
        await db.Database.ExecuteSqlRawAsync(await File.ReadAllTextAsync(CrewTaskRouteTestData.SchemaPath("RC4-WEB-PM-06.schema.sql")));
        var source = await GenuineProtectedSource.Seed(db, sql);
        var incident = await db.IncidentCases.SingleAsync(c => c.ProjectId == source.Project);
        var report = await db.Reports.SingleAsync(r => r.Id == incident.ActiveReportIds.Single());
        await db.Defects.Where(d => d.Id == source.Defect).ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DefectStatus.Verified));
        Assert.False(await db.RepairObligations.AnyAsync(o => o.DefectId == source.Defect));
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Pm)).Email!);
        using var supervisor = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Supervisor)).Email!);
        using var owner = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(owner, (await db.Users.SingleAsync(u => u.Id == report.ReporterUserId)).UserName!);
        await AttachPoint(db, source, incident.Id, report.Id, source.Defect, report.OriginalEvidence.Single().Id, pm);
        var field = await db.Set<ReporterFieldSource>().SingleAsync(s => s.Kind == "FAST_TRACK" && s.RouteId == source.Road);
        var result = field.ResultId!.Value;
        var casePath = $"/api/v1/cases/{incident.Id}";
        async Task Publish(HttpStatusCode expected)
        {
            using var current = await pm.GetAsync(casePath);
            using var publication = new HttpRequestMessage(HttpMethod.Post, casePath + "/publications")
            {
                Content = JsonContent.Create(new
                {
                    reportIds = new[] { report.Id },
                    defectIds = new[] { source.Defect },
                    evidenceIds = Array.Empty<Guid>(),
                    summary = "Published W23 Fast Track acceptance",
                    repairProgressStatus = "ACCEPTED"
                })
            };
            publication.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
            publication.Headers.TryAddWithoutValidation("If-Match", current.Headers.ETag!.Tag);
            using var response = await pm.SendAsync(publication);
            Assert.True(response.StatusCode == expected, await response.Content.ReadAsStringAsync());
        }
        async Task CheckProgress(bool complete)
        {
            var progress = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/me/reports/{report.Id}/progress");
            var reports = await pm.GetFromJsonAsync<JsonElement>(casePath + "/reports");
            var web = Assert.Single(reports.GetProperty("items").EnumerateArray()).GetProperty("progress");
            Assert.Equal(complete ? "REPAIRED" : "ACCEPTED", web.GetProperty("publicStatus").GetString());
            Assert.Equal(complete ? 1 : 0, web.GetProperty("total").GetInt32());
            Assert.Equal(complete ? 1 : 0, web.GetProperty("completed").GetInt32());
            Assert.Equal(complete, web.GetProperty("complete").GetBoolean());
            Assert.Equal(complete ? 1 : 0, progress.GetProperty("total").GetInt32());
            Assert.Equal(complete ? 1 : 0, progress.GetProperty("completed").GetInt32());
            Assert.Equal(complete, progress.GetProperty("complete").GetBoolean());
            if (complete) Assert.Equal("COMPLETED", progress.GetProperty("items")[0].GetProperty("status").GetString());
            var detail = await owner.GetFromJsonAsync<JsonElement>($"/api/v1/reports/{report.Id}");
            if (complete) Assert.Equal("ACCEPTED", detail.GetProperty("repairProgress").GetProperty("status").GetString());
            else Assert.Equal(JsonValueKind.Null, detail.GetProperty("repairProgress").ValueKind);
        }
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);
        var packages = $"/api/v1/projects/{source.Project}/repair-packages";
        using var batch = await Post(pm, packages + "/submissions", new
        {
            routeId = source.Road,
            items = Array.Empty<object>(),
            fastTrackResultIds = new[] { result }
        });
        Assert.True(batch.StatusCode == HttpStatusCode.Created, await batch.Content.ReadAsStringAsync());
        var submitted = await batch.Content.ReadFromJsonAsync<JsonElement>();
        var packageId = submitted.GetProperty("packageId").GetGuid();
        var planRevisionId = submitted.GetProperty("planRevisionId").GetGuid();
        await CheckProgress(false);
        using var confirmed = await Post(supervisor, packages + $"/{packageId}/final-confirmation",
            new { planRevisionId }, batch.Headers.ETag?.Tag);
        Assert.True(confirmed.StatusCode == HttpStatusCode.OK, await confirmed.Content.ReadAsStringAsync());
        await CheckProgress(true);
        await Publish(HttpStatusCode.Conflict);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET AssignmentId={Guid.NewGuid()} WHERE Id={result}");
        await CheckProgress(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET AssignmentId={field.AssignmentId},State='TO_NORMAL' WHERE Id={result}");
        await CheckProgress(false);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET State='ACCEPTED' WHERE Id={result}");
        var payload = await db.Database.SqlQuery<string>($"SELECT ResultJson AS [Value] FROM dbo.CrewTaskResults WHERE Id={result}").SingleAsync();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskResults SET ResultJson=JSON_MODIFY(ResultJson,'$.evidenceRefs[0].fileId',{Guid.NewGuid().ToString()})
            WHERE Id={result}
            """);
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET ResultJson={payload} WHERE Id={result}");
        await CheckProgress(true);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET Round=2 WHERE Id={result}");
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.CrewTaskResults SET Round=1, [Version]=3 WHERE Id={result}");
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);
        // A changed source version cannot replace the previously confirmed proof through W45.
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskResultReviews (ResultId,[Version],ActorId,Decision,ReviewedAt)
            VALUES ({result},3,{source.Pm},'ACCEPT',{DateTimeOffset.UtcNow})
            """);
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);
        await CheckProgress(false);
        Assert.Single(await db.Notifications.Where(n => n.SourceEntityId == report.Id).ToArrayAsync());
        var obligation = RepairObligation.Create(Guid.NewGuid(), source.Project, source.Defect, RepairObligationKind.FormalRepair,
            true, RepairActualScope.Create(Guid.NewGuid(), source.Road, "fixture", "R", 1, 2, 0, 1));
        db.Add(RepairPackage.Create(Guid.NewGuid(), source.Project, source.Defect, [obligation]));
        await db.SaveChangesAsync();
        await CheckProgress(false);
        await Publish(HttpStatusCode.Conflict);

        static async Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? etag = null)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("D"));
            if (etag is not null) request.Headers.IfMatch.ParseAdd(etag);
            return await client.SendAsync(request);
        }
    }

    [Fact]
    public async Task PublishedProgressCountsDistinctDefectsPerRecipientAndNeverCompletesZeroOfZero()
    {
        await B4VerificationSchema.EnsureAsync(sql);
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var repair = await ND01OriginalWindowFixture.Prepare(db, new(source.Pm, source.Crew, source.Supervisor,
            source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = repair.Keys;
        var incident = await db.IncidentCases.SingleAsync(c => c.ProjectId == source.Project);
        var r17 = await db.Reports.SingleAsync(r => r.Id == incident.ActiveReportIds.Single());
        var other = await sql.CreateUserAsync($"progress-r18-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var now = DateTimeOffset.UtcNow;
        var original = StoredFile.Create(Guid.NewGuid(), "progress/" + Guid.NewGuid(), "report.jpg", "image/jpeg", 4,
            new string('c', 64), other.Id, now, null);
        var r18 = Report.Create(Guid.NewGuid(), other.Id, "R18", now,
            [VerifiedEvidenceReference.Create(Guid.NewGuid(), original.Id, "fixture-version", other.Id)]);
        db.AddRange(original, FileScope.CreatePrivate(Guid.NewGuid(), original.Id, other.Id, now), r18,
            new HuyCaseReportLink { Id = Guid.NewGuid(), ReportId = r18.Id, CaseId = incident.Id, StartedAt = now });
        var d1 = await db.Defects.SingleAsync(d => d.Id == source.Defect);
        var d2 = Defect.CreateFromFieldObservation(Guid.NewGuid(), source.Project, source.Route, d1.DefectTypeCode,
            DefectSeverity.Low, null, now, DefectStatus.Verified);
        db.Add(d2);
        await db.SaveChangesAsync();
        var active = JsonSerializer.Serialize(new[] { r17.Id, r18.Id });
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE IncidentCases SET ActiveReportIdsJson={active},Revision=Revision+1 WHERE Id={incident.Id}");
        await db.Defects.Where(d => d.Id == d1.Id).ExecuteUpdateAsync(s => s.SetProperty(d => d.Status, DefectStatus.Verified));
        await AttachPoint(db, source, incident.Id, r17.Id, d1.Id, r17.OriginalEvidence.Single().Id);
        await AttachPoint(db, source, incident.Id, r17.Id, d2.Id, Guid.NewGuid());
        await AttachPoint(db, source, incident.Id, r18.Id, d1.Id, r18.OriginalEvidence.Single().Id);
        await AttachPoint(db, source, incident.Id, r18.Id, d1.Id, Guid.NewGuid());
        db.ChangeTracker.Clear();

        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, (await db.Users.SingleAsync(u => u.Id == source.Pm)).Email!);
        using var owner = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var sibling = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        await H5OfflinePositiveHttpTests.LoginAsync(owner, (await db.Users.SingleAsync(u => u.Id == r17.ReporterUserId)).UserName!);
        await H5OfflinePositiveHttpTests.LoginAsync(sibling, other.UserName!);
        static string Progress(Guid id) => $"/api/v1/me/reports/{id}/progress";
        async Task AssertProgress(HttpClient client, Guid report, int completed, int total)
        {
            var body = await client.GetFromJsonAsync<JsonElement>(Progress(report));
            Assert.Equal(report, body.GetProperty("reportId").GetGuid());
            var page = await pm.GetFromJsonAsync<JsonElement>($"/api/v1/cases/{incident.Id}/reports");
            var web = Assert.Single(page.GetProperty("items").EnumerateArray(),
                row => row.GetProperty("reportId").GetGuid() == report).GetProperty("progress");
            Assert.Equal(total, web.GetProperty("total").GetInt32());
            Assert.Equal(completed, web.GetProperty("completed").GetInt32());
            Assert.Equal(total > 0 && completed == total, web.GetProperty("complete").GetBoolean());
            Assert.Equal(total, body.GetProperty("total").GetInt32());
            Assert.Equal(completed, body.GetProperty("completed").GetInt32());
            Assert.Equal(total > 0 && completed == total, body.GetProperty("complete").GetBoolean());
            var items = body.GetProperty("items").EnumerateArray().ToArray();
            Assert.Equal(total, items.Length);
            Assert.Equal(total, items.Select(i => i.GetProperty("publicRef").GetString()).Distinct().Count());
            Assert.Equal(completed, items.Count(i => i.GetProperty("status").GetString() == "COMPLETED"));
            foreach (var hidden in new[] { d1.Id, d2.Id, source.Project, incident.Id, source.Pm })
                Assert.DoesNotContain(hidden.ToString(), body.GetRawText(), StringComparison.OrdinalIgnoreCase);
            var detail = await client.GetFromJsonAsync<JsonElement>($"/api/v1/reports/{report}");
            var m12 = detail.GetProperty("repairProgress");
            if (total == 0) Assert.Equal(JsonValueKind.Null, m12.ValueKind);
            else Assert.Equal(completed == total ? "ACCEPTED" : completed == 0 ? "NOT_STARTED" : "IN_PROGRESS",
                m12.GetProperty("status").GetString());
        }
        async Task Publish(Guid report, Guid[] defects, string status)
        {
            using var current = await pm.GetAsync($"/api/v1/cases/{incident.Id}");
            var version = current.Headers.ETag!.Tag;
            var key = Guid.NewGuid().ToString();
            async Task<string> Send()
            {
                using var command = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/cases/{incident.Id}/publications")
                {
                    Content = JsonContent.Create(new
                    {
                        reportIds = new[] { report },
                        defectIds = defects,
                        evidenceIds = Array.Empty<Guid>(),
                        summary = "Published repair progress",
                        repairProgressStatus = status
                    })
                };
                command.Headers.Add("Idempotency-Key", key);
                command.Headers.TryAddWithoutValidation("If-Match", version);
                using var response = await pm.SendAsync(command);
                var body = await response.Content.ReadAsStringAsync();
                Assert.True(response.StatusCode == HttpStatusCode.Created, body);
                return body;
            }
            Assert.Equal(await Send(), await Send());
        }
        await AssertProgress(owner, r17.Id, 0, 0);
        await AssertProgress(sibling, r18.Id, 0, 0);
        Assert.Equal(HttpStatusCode.NotFound, (await sibling.GetAsync(Progress(r17.Id))).StatusCode);
        await Publish(r17.Id, [d1.Id, d2.Id], "NOT_STARTED");
        await AssertProgress(owner, r17.Id, 0, 2);
        await AssertProgress(sibling, r18.Id, 0, 0);
        await Publish(r18.Id, [d1.Id], "NOT_STARTED");
        await AssertProgress(sibling, r18.Id, 0, 1);
        Assert.False(await db.Notifications.AnyAsync(n => n.RecipientUserId == other.Id));

        var assessment = await db.Set<RepairMeasurementAssessment>().SingleAsync(a => a.ItemId == repair.Item);
        var itemVersion = await db.RepairItems.Where(row => row.Id == repair.Item)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync();
        var started = await new RepairWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System)
            .StartExecutionAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project, repair.Package, repair.Item,
                assessment.TaskId, new(Guid.NewGuid(), repair.First.Id, DateTimeOffset.UtcNow, assessment.Id),
                Guid.NewGuid().ToString(), Convert.ToBase64String(itemVersion)), default);
        Assert.Equal(201, started.Status);
        db.ChangeTracker.Clear();
        await Publish(r17.Id, [d1.Id, d2.Id], "IN_PROGRESS");
        // An isolated historical PM decision supplies acceptance. No B5 execution is inferred.
        var obligation = await db.RepairObligations.SingleAsync(o => o.DefectId == d1.Id);
        var decision = Guid.NewGuid();
        var accepted = DateTimeOffset.UtcNow;
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO RepairDecisions (Id,ItemId,ObligationId,DefectId,Mode,ActorId,Role,Reason,At,Result) VALUES ({decision},{repair.Item},{obligation.Id},{d1.Id},2,{source.Pm},2,'historical acceptance',{accepted},3)");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE RepairItems SET EffectiveDecisionId={decision},State=7 WHERE Id={repair.Item}");
        await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE RepairObligations SET EffectiveResolutionHeadDecisionId={decision},EffectiveResolutionDecisionId={decision} WHERE Id={obligation.Id}");
        await db.Database.ExecuteSqlInterpolatedAsync($"INSERT INTO RepairObligationResolutionEvents (DecisionId,Accepted,At,ObligationId) VALUES ({decision},1,{accepted},{obligation.Id})");
        db.ChangeTracker.Clear();
        // A stale aggregate IN_PROGRESS may not disclose a new accepted subset before publication.
        await AssertProgress(owner, r17.Id, 0, 0);
        await AssertProgress(sibling, r18.Id, 0, 0);
        await Publish(r17.Id, [d1.Id, d2.Id], "IN_PROGRESS");
        await AssertProgress(owner, r17.Id, 1, 2);
        Assert.False(await db.Notifications.AnyAsync(n => n.SourceEntityId == r17.Id || n.SourceEntityId == r18.Id));
        await Publish(r18.Id, [d1.Id], "ACCEPTED");
        await AssertProgress(sibling, r18.Id, 1, 1);
        await Publish(r18.Id, [d1.Id], "ACCEPTED");
        await AssertProgress(sibling, r18.Id, 1, 1);
        var notice = await db.Notifications.SingleAsync(n => n.SourceEntityId == r18.Id);
        Assert.Equal(other.Id, notice.RecipientUserId);
        Assert.True(await db.OutboxMessages.AnyAsync(m => m.Id == notice.Id));
        var noticePath = $"/api/v1/notifications/{notice.Id}";
        Assert.Equal(HttpStatusCode.OK, (await sibling.GetAsync(noticePath)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.GetAsync(noticePath)).StatusCode);
        await db.Set<PointDefectLink>().Where(l => l.ReportId == r18.Id)
            .ExecuteUpdateAsync(s => s.SetProperty(l => l.EndedAt, DateTimeOffset.UtcNow));
        await AssertProgress(sibling, r18.Id, 0, 0);
        Assert.Equal(HttpStatusCode.NotFound, (await sibling.GetAsync(noticePath)).StatusCode);
        await AssertProgress(owner, r17.Id, 1, 2);

        var negative = CaseConclusion.Create(Guid.NewGuid(), CaseConclusionOutcome.NoDefect, [], [],
            "Historical no-defect conclusion", DateTimeOffset.UtcNow);
        db.Add(negative).Property<Guid>("CaseId").CurrentValue = incident.Id;
        await db.SaveChangesAsync();
        await AssertProgress(owner, r17.Id, 0, 0);
        Assert.False(await db.Notifications.AnyAsync(n => n.SourceEntityId == r17.Id));
    }

    private async Task AttachPoint(RoadGuardDbContext db, GenuineProtectedSource.Source source,
        Guid caseId, Guid report, Guid defect, Guid evidence, HttpClient? fastTrackPm = null)
    {
        var now = DateTimeOffset.UtcNow;
        var task = Guid.NewGuid();
        var photos = new List<UploadSession>();
        for (var i = 0; i < (fastTrackPm is null ? 3 : 6); i++)
        {
            var purpose = i < 3 ? "BEFORE" : "AFTER";
            var file = StoredFile.Create(Guid.NewGuid(), "field/" + Guid.NewGuid(), "before.jpg", "image/jpeg", 4,
                new string('a', 64), source.Crew, now, null);
            var upload = UploadSession.Create(Guid.NewGuid(), file.Id, source.Crew, file.StorageUri, purpose,
                file.MimeType, file.SizeBytes, file.Checksum, 8388608, now.AddHours(1));
            upload.StartUploading("fixture", now);
            db.AddRange(file, upload, FileScope.Create(Guid.NewGuid(), file.Id, source.Project, task, source.Crew, purpose, now));
            photos.Add(upload);
        }
        await db.SaveChangesAsync();
        foreach (var photo in photos) photo.StartVerification(Convert.ToBase64String(photo.RowVersion), now);
        await db.SaveChangesAsync();
        foreach (var photo in photos) photo.MarkVerified();
        await db.SaveChangesAsync();
        var files = photos.Select(p => p.FileId).ToArray();
        var point = await B4VerificationSchema.SeedFieldAsync(sql, source.Project, source.Road, source.Route,
            caseId, report, evidence, files, 10m, 105m);
        var field = await db.Set<ReporterFieldSource>().SingleAsync(f => f.PointId == point);
        if (fastTrackPm is not null) await ReviewFastTrackAsync(db, source, field, files, fastTrackPm);
        db.Add(new PointDefectLink
        {
            Id = Guid.NewGuid(),
            PointId = point,
            ResultId = field.ResultId!.Value,
            ProjectId = source.Project,
            RouteId = source.Road,
            ReportId = report,
            CaseId = caseId,
            ActorId = source.Pm,
            DefectId = defect,
            SourceVersion = Convert.ToBase64String(field.RowVersion),
            Action = "LINK",
            Reason = "Confirmed field source",
            EvidenceFileIdsJson = JsonSerializer.Serialize(files),
            CreatedAt = DateTimeOffset.UtcNow
        });
        await db.SaveChangesAsync();
    }

    private static async Task ReviewFastTrackAsync(RoadGuardDbContext db, GenuineProtectedSource.Source source,
        ReporterFieldSource field, Guid[] files, HttpClient pm)
    {
        field.Kind = "FAST_TRACK";
        field.State = "PENDING_PM";
        var now = DateTimeOffset.UtcNow;
        var draft = Guid.NewGuid();
        var revision = Guid.NewGuid();
        var deviceId = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(source.Crew, deviceId.ToString("D"));
        var device = OfflineDeviceRegistration.Register(Guid.NewGuid(), source.Project, source.Crew, deviceId, 1,
            UserRoleCode.RepairCrew, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey, now);
        db.Add(device);
        await db.SaveChangesAsync();
        await CrewTaskRouteTestData.SeedRoute(db, source.Project, source.Road, "w23-fast-track", [(source.Road, source.Route)]);
        var payload = JsonSerializer.Serialize(new
        {
            code = "POTHOLE",
            before = files.Take(3).Select(fileId => new { fileId }),
            after = files.Skip(3).Select(fileId => new { fileId }),
            evidenceRefs = files.Select(fileId => new { fileId, sourceId = Guid.NewGuid() })
        });
        const string json = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.ProjectFastTrackPolicyDrafts (Id,ProjectId,CreatedAt,CreatedBy,Definition)
            VALUES ({draft},{source.Project},{now},{source.Pm},{json});
            INSERT dbo.ProjectFastTrackPolicyRevisions (Id,ProjectId,DraftId,RevisionNo,EffectiveAt,PublishedBy,Methods)
            VALUES ({revision},{source.Project},{draft},1,{now},{source.Pm},'[]');
            INSERT dbo.CrewTasks (Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,
                AssignmentId,CrewId,RevisionId,AssignedAt,AcceptedAt,DeviceRegistrationId,DeviceId,SnapshotId,TimeAnchorId)
            VALUES ({field.TaskId},{source.Project},{source.Road},'FIELD','ACCEPTED',{now.AddDays(1)},{now},{source.Pm},
                {json},{json},{field.AssignmentId},{source.Crew},{revision},{now},{now},{device.Id},{deviceId},{Guid.NewGuid()},{Guid.NewGuid()});
            INSERT dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,
                VerificationTargetId,Kind,PointId,ResultJson,State,ReceivedAt)
            VALUES ({field.ResultId},{source.Project},{field.TaskId},{field.AssignmentId},1,{Guid.NewGuid()},{new string('f', 64)},
                {field.PointId},'FAST_TRACK',{field.PointId},{payload},'PENDING_PM',{now});
            """);
        using var review = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/projects/{source.Project}/results/{field.ResultId}/review")
        {
            Content = JsonContent.Create(new { decision = "ACCEPT", severity = "LOW", reason = "Verified before and after photos" })
        };
        review.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        review.Headers.Add("If-Match", "\"AAAAAAAAAAE=\"");
        using var response = await pm.SendAsync(review);
        Assert.True(response.StatusCode == HttpStatusCode.OK, await response.Content.ReadAsStringAsync());
        await db.Entry(field).ReloadAsync();
        Assert.Equal("ACCEPTED", field.State);
    }
}
