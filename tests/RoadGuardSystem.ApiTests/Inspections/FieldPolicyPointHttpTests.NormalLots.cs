using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.DTOs;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Integration;
using RoadGuardSystem.Services.Implementations.Defects;
using Xunit;

using System.Net;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
namespace RoadGuardSystem.ApiTests.Inspections;

public sealed partial class FieldPolicyPointHttpTests
{
    [Theory]
    [InlineData(3)]
    [InlineData(100)]
    public async Task NormalLotRoundTrip(int size)
    {
        using var log = new PointErrorLog();
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, loggerProvider: log);
        await using var db = sql.CreateDbContext();
        var s = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, s.Pm);
        using var sup = await Login(factory, s.Supervisor);
        using var crew = await Login(factory, s.Crew);
        var config = factory.Services.GetRequiredService<IConfiguration>();
        config["Features:DefectGroupsEnabled"] = "true";
        config["Features:NormalRepairLotsEnabled"] = "true";
        var type = await db.Defects.Where(x => x.Id == s.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        var option = new NormalLotOption("CARRIAGEWAY", "Carriageway", "RESURFACE", "Resurface", type, "v1", "catalog-1",
            DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(2));
        foreach (var kv in JsonSerializer.SerializeToElement(option).EnumerateObject())
            config[$"NormalRepairLots:Projects:{s.Project}:Options:0:{kv.Name}"] = kv.Value.ToString();
        var root = $"/api/v1/projects/{s.Project}";
        var path = root + "/normal-repair-lots";
        async Task<JsonElement> Check(HttpResponseMessage response, HttpStatusCode status = HttpStatusCode.Created)
        {
            if ((int)response.StatusCode >= 500) Assert.Fail(log.Failure);
            return await Body(response, status);
        }
        var ids = new List<Guid> { s.Defect };
        for (var i = 1; i < size; i++) ids.Add((await AddPolicyBatchDefect(s)).Id);
        var defects = await db.Defects.Where(x => ids.Contains(x.Id)).Select(x => new
        { defectId = x.Id, defectVersion = Convert.ToBase64String(EF.Property<byte[]>(x, "RowVersion")) }).ToArrayAsync();
        using var g = await Post(pm, root + "/defect-groups", new { displayName = "Owned NORMAL sources", defects });
        var group = (await Check(g)).GetProperty("id").GetGuid();
        using var b = await Post(pm, root + $"/defect-groups/{group}/measurement-batches", new
        {
            assignedToUserId = s.Crew,
            dueAt = DateTimeOffset.UtcNow.AddHours(2),
            items = defects.Select(x => new
            {
                x.defectId,
                x.defectVersion,
                sourceKind = "REPORTER",
                routeVersionId = s.Route,
                segmentSetId = s.Set,
                purpose = "PRE_MEASUREMENT",
                requiredMeasurementType = 4,
                measurementScope = "{}"
            }).ToArray()
        }, g.Headers.ETag!.Tag);
        var batch = (await Check(b)).GetProperty("id").GetGuid();
        var rows = await db.Set<MeasurementBatchItem>().AsNoTracking().Where(x => x.BatchId == batch).ToArrayAsync();
        Assert.Equal(size, rows.Length);
        var members = new List<LotMemberInput>();
        foreach (var r in rows)
        {
            var meters = 1m + members.Count * .05m;
            await MeasureLot(db, s with { Defect = r.DefectId }, meters, r.FieldTaskId);
            members.Add(new(r.Id, r.FieldTaskId, r.DefectId, new(s.Road, s.Route, s.Set, null, null, meters - .02m, meters + .02m, 0, 1)));
        }
        var version = Convert.ToBase64String(await db.Set<MeasurementBatch>().Where(x => x.Id == batch).Select(x => x.RowVersion).SingleAsync());
        var proposal = new LotProposal(batch, version, "Owned NORMAL lot", new(option.RoadPart, option.MethodCode, "Resurface measured part", "v1"), members.ToArray());
        if (size == 3)
        {
            using var dry = await pm.GetAsync(root + $"/measurement-batches/{batch}/normal-reconciliation");
            var findings = (await Check(dry, HttpStatusCode.OK)).Deserialize<LotPreview>(Json)!;
            Assert.Equal(3, findings.BlockingReasons.Count(x => x.Code == "GROUPING_CONTEXT_MISSING"));
            Assert.DoesNotContain(findings.BlockingReasons, x => x.Code is "DEFECT_NOT_VERIFIED" or "MEASUREMENT_NOT_CONFIRMED");
            using var denied = await crew.GetAsync(path);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode);
            using var wrong = await Post(sup, path, proposal);
            Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
            using var csrf = await Login(factory, s.Pm);
            csrf.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var forbidden = await Post(csrf, path, proposal);
            Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
            async Task<LotPreview> Inspect(params LotMemberInput[] selected)
            {
                using var view = await Post(pm, path + "/preview", proposal with { Members = selected });
                return (await Check(view, HttpStatusCode.OK)).Deserialize<LotPreview>(Json)!;
            }
            Assert.Contains((await Inspect(members[0])).BlockingReasons, x => x.Code == "GROUP_SIZE_INVALID");
            Assert.Empty((await Inspect(members[0], members[1])).BlockingReasons);
            Assert.Contains((await Inspect(members[0] with { SourceHash = "wrong" }, members[1])).BlockingReasons, x => x.Code == "MEASUREMENT_HASH_CHANGED");
            Assert.Contains((await Inspect(members[0] with { Scope = members[1].Scope }, members[1])).BlockingReasons, x => x.Code == "APPROVED_SCOPE_CHANGED");
            using var mismatch = await Post(pm, path + "/preview", proposal with { Members = [members[0] with { DefectId = members[2].DefectId }, members[1]] });
            Assert.Equal(HttpStatusCode.Conflict, mismatch.StatusCode);
            Assert.False(await db.Set<NormalRepairLot>().AnyAsync(x => x.ProjectId == s.Project));
        }
        var timer = System.Diagnostics.Stopwatch.StartNew();
        using var preview = await Post(pm, path + "/preview", proposal);
        var result = (await Check(preview, HttpStatusCode.OK)).Deserialize<LotPreview>(Json)!;
        Assert.Empty(result.BlockingReasons);
        Assert.Equal(size, result.Members.Length);
        proposal = proposal with { PreviewHash = result.PreviewHash };
        using var submit = await Post(pm, path, proposal);
        var pending = (await Check(submit)).Deserialize<LotDetail>(Json)!;
        Assert.Equal("PENDING_APPROVAL", pending.State);
        var lot = path + "/" + pending.LotId;
        using var queue = await sup.GetAsync(path + "?state=PENDING_APPROVAL");
        Assert.Equal(pending.LotId, Assert.Single((await Check(queue, HttpStatusCode.OK)).Deserialize<LotPage>(Json)!.Items).LotId);
        var tag = submit.Headers.ETag!.Tag;
        var decision = new LotDecision("Approve verified measured plan");
        async Task Inject(bool approve, Func<Task<HttpResponseMessage>> attempt)
        {
            var outbox = await db.OutboxMessages.CountAsync();
            await db.Database.ExecuteSqlRawAsync(approve ?
                """
                CREATE TRIGGER dbo.TR_OwnedLotFailure ON dbo.NormalGroupingContexts AFTER INSERT AS
                BEGIN
                IF EXISTS (SELECT 1 FROM inserted i WHERE (SELECT COUNT(*) FROM dbo.NormalGroupingContexts c WHERE c.ProjectId=i.ProjectId)=2)
                    THROW 53991, 'Owned approval fault at second context', 1;
                END
                """ :
                """
                CREATE TRIGGER dbo.TR_OwnedLotFailure ON dbo.RepairFieldTaskBindings AFTER INSERT AS
                BEGIN
                IF EXISTS (SELECT 1 FROM inserted i WHERE (SELECT COUNT(*) FROM dbo.RepairFieldTaskBindings c WHERE c.ProjectId=i.ProjectId)=2)
                    THROW 53992, 'Owned dispatch fault at second binding', 1;
                END
                """);
            try
            {
                using var failed = await attempt();
                Assert.True((int)failed.StatusCode >= 500);
                Assert.Contains(approve ? "second context" : "second binding", log.Failure, StringComparison.Ordinal);
            }
            finally { await db.Database.ExecuteSqlRawAsync("DROP TRIGGER dbo.TR_OwnedLotFailure"); }
            Assert.Equal(outbox, await db.OutboxMessages.CountAsync());
            Assert.Equal(size, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == s.Project));
            Assert.False(await db.Set<NormalGroupDispatchIntent>().AnyAsync(x => x.ProjectId == s.Project));
            Assert.Equal(approve ? 0 : size, await db.RepairItems.CountAsync(x => x.ProjectId == s.Project));
            Assert.Equal(approve ? 0 : size, await db.Set<NormalGroupingContext>().CountAsync(x => x.ProjectId == s.Project));
            Assert.Equal(approve ? 0 : 1, await db.Set<NormalDispatchGroup>().CountAsync(x => x.ProjectId == s.Project));
        }
        var approvalKey = Guid.NewGuid().ToString();
        if (size == 3)
        {
            using var returned = await Post(sup, lot + "/request-revision", new LotDecision("Correct first point", [rows[0].Id]), tag);
            Assert.Equal("REVISION_REQUIRED", (await Check(returned)).GetProperty("state").GetString());
            using var revised = await Post(pm, lot + "/revisions", proposal, returned.Headers.ETag!.Tag);
            Assert.Equal(2, (await Check(revised)).GetProperty("revision").GetInt32());
            using var stale = await Post(sup, lot + "/approve", decision, tag);
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            tag = revised.Headers.ETag!.Tag;
            using var old = await sup.GetAsync(lot + "?revision=1");
            Assert.Empty((await Check(old, HttpStatusCode.OK)).Deserialize<LotDetail>(Json)!.AllowedActions);
            await Inject(true, () => Post(sup, lot + "/approve", decision, tag, approvalKey));
        }
        async Task<HttpResponseMessage> Race(HttpClient actor, string endpoint, object body, string etag, string requestKey)
        {
            if (size != 3) return await Post(actor, endpoint, body, etag, requestKey);
            var pair = await Task.WhenAll(Post(actor, endpoint, body, etag, requestKey), Post(actor, endpoint, body, etag));
            Assert.Single(pair, x => x.StatusCode == HttpStatusCode.Created);
            using var loser = Assert.Single(pair, x => x.StatusCode != HttpStatusCode.Created);
            Assert.Equal(HttpStatusCode.PreconditionFailed, loser.StatusCode);
            return pair.Single(x => x.StatusCode == HttpStatusCode.Created);
        }
        timer.Restart();
        using var approval = await Race(sup, lot + "/approve", decision, tag, approvalKey);
        var ready = (await Check(approval)).Deserialize<LotDetail>(Json)!;
        Assert.Equal("READY_TO_DISPATCH", ready.State);
        Assert.Equal(size, ready.ApprovedCount);
        Assert.Equal(size, await db.Set<NormalGroupingContext>().CountAsync(x => x.ProjectId == s.Project));
        Assert.Equal(size, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == s.Project));
        using var reopen = await pm.GetAsync(lot);
        Assert.Contains("dispatch", (await Check(reopen, HttpStatusCode.OK)).Deserialize<LotDetail>(Json)!.AllowedActions);
        var dispatch = new LotDispatch(s.Crew, DateTimeOffset.UtcNow.AddDays(1), "Use approved measured scope");
        var key = Guid.NewGuid().ToString();
        if (size == 3) await Inject(false, () => Post(pm, lot + "/dispatches", dispatch, reopen.Headers.ETag!.Tag, key));
        timer.Restart();
        using var send = await Race(pm, lot + "/dispatches", dispatch, reopen.Headers.ETag!.Tag, key);
        key = send.RequestMessage!.Headers.GetValues("Idempotency-Key").Single();
        var receipt = (await Check(send)).Deserialize<NormalGroupDispatchReceipt>(Json)!;
        Assert.Equal("COMMITTED", receipt.State);
        using var retry = await Post(pm, lot + "/dispatches", dispatch, reopen.Headers.ETag.Tag, key);
        Assert.Equal(receipt, (await Check(retry)).Deserialize<NormalGroupDispatchReceipt>(Json));
        Assert.True(retry.Headers.Contains("Idempotency-Replayed"));
        using var after = await pm.GetAsync(lot);
        var actual = (await Check(after, HttpStatusCode.OK)).Deserialize<LotDetail>(Json)!;
        Assert.Equal(size, actual.AssignedCount);
        Assert.Equal(size, actual.Tasks.Select(x => x.TaskId).Distinct().Count());
        Assert.Equal(size * 2, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == s.Project));
        Assert.Equal(receipt.IntentId, actual.IntentId);
        using var progress = await pm.GetAsync(root + $"/normal-dispatch-groups/{receipt.GroupId}/dispatches/{receipt.IntentId}");
        var steps = (await Check(progress, HttpStatusCode.OK)).Deserialize<NormalGroupDispatchProgress>(Json)!.Steps;
        Assert.Equal(size, steps.Length);
        Assert.All(steps, step => Assert.Contains(actual.Tasks, x => x.ItemId == step.ItemId && x.TaskId == step.TaskId && x.CrewId == s.Crew));
        using var mobile = await crew.GetAsync(root + $"/field-inspection-tasks/{steps[0].TaskId}");
        var task = await Check(mobile, HttpStatusCode.OK);
        Assert.Equal(dispatch.Instructions, task.GetProperty("instructions").GetString());
        if (size == 3)
        {
            using var changed = await Post(pm, lot + "/dispatches", dispatch with { Instructions = "Different" }, reopen.Headers.ETag.Tag, key);
            Assert.Equal(HttpStatusCode.Conflict, changed.StatusCode);
            foreach (var work in actual.Tasks.Take(2))
            {
                var taskPath = root + $"/field-inspection-tasks/{work.TaskId}";
                var itemPath = root + $"/repair-packages/{work.PackageId}/items/{work.ItemId}";
                var executionPath = itemPath + $"/tasks/{work.TaskId}";
                async Task<JsonElement> Command(string endpoint, object payload, bool field = false, bool manager = false)
                {
                    using var current = await (field ? crew : pm).GetAsync(field ? taskPath : itemPath);
                    await Check(current, HttpStatusCode.OK);
                    using var sent = await Post(manager ? pm : crew, endpoint, payload, current.Headers.ETag!.Tag);
                    return await Check(sent);
                }
                await Command(taskPath + "/accept", new { reason = "Accept approved work" }, true);
                await Command(taskPath + "/start", new { originId = Guid.NewGuid(), claimedAt = DateTimeOffset.UtcNow }, true);
                using var started = await crew.GetAsync(taskPath);
                var first = (await Check(started, HttpStatusCode.OK)).GetProperty("firstStartOriginId").GetGuid();
                var assessment = await Command(executionPath + "/assessment", new { originId = Guid.NewGuid(), fieldFirstStartId = first });
                var execution = await Command(executionPath + "/execution-start", new
                {
                    originId = Guid.NewGuid(),
                    fieldFirstStartId = first,
                    claimedAt = DateTimeOffset.UtcNow,
                    assessmentId = assessment.GetProperty("id").GetGuid()
                });
                var finish = await Command(executionPath + "/execution-finish", new
                {
                    originId = Guid.NewGuid(),
                    executionStartId = execution.GetProperty("id").GetGuid(),
                    claimedAt = DateTimeOffset.UtcNow
                });
                var now = DateTimeOffset.UtcNow;
                var afterFile = StoredFile.Create(Guid.NewGuid(), "owned-after/" + Guid.NewGuid(), "after.jpg", "image/jpeg", 4,
                    new string('c', 64), s.Crew, now, null);
                var upload = UploadSession.Create(Guid.NewGuid(), afterFile.Id, s.Crew, afterFile.StorageUri, "AFTER", "image/jpeg", 4,
                    afterFile.Checksum, 8388608, now.AddHours(24));
                upload.StartUploading("fixture", now);
                db.AddRange(afterFile, upload, FileScope.Create(Guid.NewGuid(), afterFile.Id, s.Project, work.TaskId!.Value, s.Crew, "AFTER", now));
                await db.SaveChangesAsync();
                upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
                await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync(); db.ChangeTracker.Clear();
                var measured = actual.Members.Single(x => x.DefectId == work.DefectId);
                var submission = await Command(taskPath + "/submissions", new
                {
                    originId = Guid.NewGuid(),
                    startOriginId = first,
                    captureType = "REPAIR_CLAIM",
                    repaired = true,
                    measurements = new[] { new { sampleId = "area", type = "Area", value = 1, state = "KNOWN", dimension = "AREA",
                        unit = "m²", locationReason = "on road", instrument = "area gauge", method = "area measurement" } },
                    evidence = new[] { new { captureOriginId = Guid.NewGuid(), fileId = afterFile.Id, purpose = "AFTER",
                        checksumSha256 = afterFile.Checksum, mediaType = afterFile.MimeType, capturedAt = now, attemptChecklist = "POST_REPAIR_CAPTURE" } },
                    locationProof = new
                    {
                        kind = "POSITION_CHECKLIST",
                        checklist = "ROUTE_CHAINAGE_MARKINGS_CONFIRMED",
                        observedRouteVersionId = s.Route,
                        observedChainageMeters = measured.Source.ChainageMeters
                    }
                }, true);
                var fieldSubmissionId = submission.GetProperty("id").GetGuid();
                await Command(executionPath + "/attempts", new
                {
                    fieldSubmissionId,
                    expectedContentHash = submission.GetProperty("contentHash").GetString(),
                    executionFinishId = finish.GetProperty("id").GetGuid()
                });
                if (work == actual.Tasks[0])
                    await Command(executionPath + "/attempts/reviews", new
                    {
                        fieldSubmissionId,
                        decision = "SUPPLEMENT",
                        reason = "Provide another photograph"
                    }, manager: true);
            }
            using var partialRead = await pm.GetAsync(lot);
            var currentLot = (await Check(partialRead, HttpStatusCode.OK)).Deserialize<LotDetail>(Json)!;
            Assert.Equal(2, currentLot.SubmittedCount);
            Assert.Equal(0, currentLot.ConfirmedCount);
            Assert.Equal("IN_PROGRESS", currentLot.State);
            Assert.Single(currentLot.SupplementRequiredItemIds);
            using var groupDetail = await pm.GetAsync(root + $"/normal-dispatch-groups/{receipt.GroupId}");
            await Check(groupDetail, HttpStatusCode.OK);
            using var early = await Post(pm, root + $"/normal-dispatch-groups/{receipt.GroupId}/closure",
                new NormalGroupCloseInput(true, "Premature closure"), groupDetail.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.Conflict, early.StatusCode);
            var blocked = await Assert.ThrowsAsync<SqlException>(() => db.Database.GetService<IMigrator>()
                .MigrateAsync("20261221113632_OfflineFieldPolicyPointBindings"));
            Assert.Equal(53444, blocked.Number);
            Assert.Equal(2, await db.Set<NormalRepairLot>().CountAsync(x => x.LotId == pending.LotId));
        }
    }
    private static async Task MeasureLot(RoadGuardDbContext db, GenuineProtectedSource.Source s, decimal meters, Guid taskId)
    {
        async Task<FieldWorkflowResult> Field(Guid? task, Guid actor, UserRoleCode role, string action, object input)
        {
            db.ChangeTracker.Clear();
            var version = task is Guid id ? Convert.ToBase64String(await db.FieldInspectionTasks.Where(x => x.Id == id).Select(x => x.RowVersion).SingleAsync()) : null;
            var result = await new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System)
                .ExecuteAsync(new(s.Project, task, action, BoundaryFactMappings.ToFacts(input), Guid.NewGuid().ToString(), version,
                    new(actor, role, actor, "DIRECT", true)), _ => Task.FromResult(true), default);
            Assert.True(result.Status == 201, $"{action}: {result.Status}/{result.Code}");
            return result;
        }
        await Field(taskId, s.Crew, UserRoleCode.RepairCrew, "accept", new FieldTaskActionInput("accept"));
        await Field(taskId, s.Crew, UserRoleCode.RepairCrew, "start", new FieldStartInput(Guid.NewGuid(), DateTimeOffset.UtcNow));
        var first = await db.Set<FieldTaskStartOrigin>().AsNoTracking().SingleAsync(x => x.TaskId == taskId);
        var now = DateTimeOffset.UtcNow;
        var photo = StoredFile.Create(Guid.NewGuid(), "owned-normal/" + Guid.NewGuid().ToString("N"), "measure.jpg", "image/jpeg", 4, new string('a', 64), s.Crew, now, null);
        var upload = UploadSession.Create(Guid.NewGuid(), photo.Id, s.Crew, photo.StorageUri, "MEASUREMENT", "image/jpeg", 4, new string('a', 64), 8388608, now.AddHours(24));
        upload.StartUploading("owned-sql-fixture", now);
        db.AddRange(photo, upload, FileScope.Create(Guid.NewGuid(), photo.Id, s.Project, taskId, s.Crew, "MEASUREMENT", now));
        await db.SaveChangesAsync(); upload.StartVerification(Convert.ToBase64String(upload.RowVersion), now);
        await db.SaveChangesAsync(); upload.MarkVerified(); await db.SaveChangesAsync();
        await Field(taskId, s.Crew, UserRoleCode.RepairCrew, "submit", new FieldSubmissionInput(Guid.NewGuid(), first.Id, null,
            [new("area", "Area", 1, "KNOWN", null, "AREA", "m²", null, null, "chainage markings", "area gauge", "area measurement")],
            [new(Guid.NewGuid(), photo.Id, "MEASUREMENT", new string('a', 64), "image/jpeg", now, null)],
            new("POSITION_CHECKLIST", "ROUTE_CHAINAGE_MARKINGS_CONFIRMED", null, null, ObservedRouteVersionId: s.Route, ObservedChainageMeters: (double)meters),
            "MEASUREMENT", null, null));
        var submission = await db.FieldInspectionSubmissions.AsNoTracking().SingleAsync(x => x.TaskId == taskId);
        Assert.Equal("READY", submission.Readiness);
        await Field(taskId, s.Pm, UserRoleCode.ProjectManager, "review", new FieldReviewInput(submission.Id, "CONFIRM", "Accepted measured source"));
        var scope = new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System);
        var producer = new AnhHuyProducerService(new AnhHuyFactsRepository(db),
            new GeometryWorkflowPersistenceService(db, new IdempotencyOperationService(db)), scope,
            new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System));
        var verifiedSource = await producer.ResolveFieldSourceAsync(s.Pm, UserRoleCode.ProjectManager, s.Project,
            s.Defect, taskId, submission.Id, submission.ContentHash);
        Assert.Equal(AnhHuyProducerStatus.Ready, verifiedSource.Status);
        var verify = new DefectWorkflowService(new DefectWorkflowRepository(db), new CandidateDecisionRepository(db),
            new CaseWorkflowRepository(db), producer, scope, new IdempotencyOperationService(db));
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == s.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var verification = await verify.VerifyAsync(s.Pm, UserRoleCode.ProjectManager, s.Project, s.Defect,
            new("CONFIRM", "FIELD", verifiedSource.Facts!.EvidenceIds, "Verified FIELD source", taskId, submission.Id, submission.ContentHash),
            Guid.NewGuid().ToString(), "\"" + defectVersion + "\"", null, default);
        Assert.Equal(200, verification.Status);
    }

    [Fact]
    public async Task NormalOptionsUseDefaultCatalogWhenProjectCatalogIsMissing()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var s = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, s.Pm);
        var config = factory.Services.GetRequiredService<IConfiguration>();
        var type = await db.Defects.Where(x => x.Id == s.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        var prefix = "NormalRepairLots:DefaultOptions:0:";
        config[prefix + "RoadPart"] = "CARRIAGEWAY";
        config[prefix + "RoadPartLabel"] = "Carriageway";
        config[prefix + "MethodCode"] = "RESURFACE";
        config[prefix + "MethodLabel"] = "Resurface";
        config[prefix + "DefectTypeCode"] = type;
        config[prefix + "ChecklistVersion"] = "v1";
        config[prefix + "Version"] = "default-catalog-1";
        config[prefix + "EffectiveFrom"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
        config[prefix + "EffectiveTo"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O");

        using var response = await pm.GetAsync($"/api/v1/projects/{s.Project}/normal-repair-options");
        var body = await Body(response, HttpStatusCode.OK);
        var options = body.EnumerateArray().ToArray();
        var option = Assert.Single(options.Where(x => x.GetProperty("version").GetString() == "default-catalog-1"));
        Assert.Equal("CARRIAGEWAY", option.GetProperty("roadPart").GetString());
        Assert.Equal("RESURFACE", option.GetProperty("methodCode").GetString());
        Assert.Equal("default-catalog-1", option.GetProperty("version").GetString());
    }

    [Fact]
    public async Task NormalOptionsPreferNonEmptyProjectCatalogOverDefaultCatalog()
    {
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        await using var db = sql.CreateDbContext();
        var s = await GenuineProtectedSource.Seed(db, sql);
        using var pm = await Login(factory, s.Pm);
        var config = factory.Services.GetRequiredService<IConfiguration>();
        var type = await db.Defects.Where(x => x.Id == s.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        void Put(string prefix, string method, string version)
        {
            config[prefix + "RoadPart"] = "CARRIAGEWAY";
            config[prefix + "RoadPartLabel"] = "Carriageway";
            config[prefix + "MethodCode"] = method;
            config[prefix + "MethodLabel"] = method;
            config[prefix + "DefectTypeCode"] = type;
            config[prefix + "ChecklistVersion"] = "v1";
            config[prefix + "Version"] = version;
            config[prefix + "EffectiveFrom"] = DateTimeOffset.UtcNow.AddMinutes(-1).ToString("O");
            config[prefix + "EffectiveTo"] = DateTimeOffset.UtcNow.AddHours(1).ToString("O");
        }
        Put("NormalRepairLots:DefaultOptions:0:", "DEFAULT_METHOD", "default-catalog-1");
        Put($"NormalRepairLots:Projects:{s.Project:D}:Options:0:", "PROJECT_METHOD", "project-catalog-1");

        using var response = await pm.GetAsync($"/api/v1/projects/{s.Project}/normal-repair-options");
        var option = Assert.Single((await Body(response, HttpStatusCode.OK)).EnumerateArray());
        Assert.Equal("PROJECT_METHOD", option.GetProperty("methodCode").GetString());
        Assert.Equal("project-catalog-1", option.GetProperty("version").GetString());
    }
}
