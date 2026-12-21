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
using RoadGuardSystem.IntegrationTests.Infrastructure;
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

namespace RoadGuardSystem.IntegrationTests.Repairs;

public sealed class NormalDispatchSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static NormalDispatchRepository Repo(RoadGuardDbContext db)
    {
        var receipts = new IdempotencyOperationService(db);
        return new(db, receipts, new RepairWorkflowRepository(db, receipts, TimeProvider.System), TimeProvider.System);
    }
    private static T Value<T>(RepairWorkflowResult result) => result.Value is JsonElement element
        ? element.Deserialize<T>(Json)! : Assert.IsType<T>(result.Value);

    [Theory]
    [InlineData("valid")]
    [InlineData("stale-member")]
    [InlineData("incompatible-method")]
    [InlineData("assignment-denial")]
    public async Task ActualAcceptedSourcesReserveWholeGroupAndKeepIndependentNativeAssignments(string condition)
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var second = source with { Defect = await AdditionalDefect(db, source) };
        var first = await Prepare(db, source, 2m, "PATCH");
        var other = await Prepare(db, second, 8m, condition == "incompatible-method" ? "OVERLAY" : "PATCH");
        var repo = Repo(db);
        var candidates = await repo.CandidatesAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, default);
        Assert.Equal(200, candidates.Status);
        var facts = Value<NormalGroupCandidatesFact>(candidates);
        Assert.Equal(2, facts.Items.Length);
        Assert.True(facts.Suggestions.Suggestions.Count == (condition == "incompatible-method" ? 0 : 1), JsonSerializer.Serialize(facts, Json));
        var selections = facts.Items.Select(x => new NormalGroupSelection(x.ItemId, x.Context!.Id,
            condition == "stale-member" && x.ItemId == other.Item ? Convert.ToBase64String(new byte[8]) : x.ItemVersion)).ToArray();
        var key = Guid.NewGuid().ToString(); var input = new NormalGroupCreateInput("Owned synthetic NORMAL coordination", selections);
        var created = await repo.CreateAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, input, key, default);
        if (condition is "stale-member" or "incompatible-method")
        {
            Assert.Equal(409, created.Status);
            Assert.False(await db.Set<NormalDispatchGroup>().AnyAsync(x => x.ProjectId == source.Project));
            Assert.False(await db.Set<NormalDispatchGroupMember>().AnyAsync(x => x.ProjectId == source.Project));
            return;
        }
        Assert.Equal(201, created.Status); var group = Value<NormalGroupFact>(created);
        Assert.Equal(400, (await repo.CreateAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            input with { Members = [null!, selections[0]] }, Guid.NewGuid().ToString(), default)).Status);
        var replay = await repo.CreateAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, input, key, default);
        Assert.True(replay.Replayed); Assert.Equal(group.Id, Value<NormalGroupFact>(replay).Id);
        Assert.Equal(2, group.Members.Length); Assert.Equal(0, group.ConfirmedCount);
        Assert.Equal(403, (await repo.CreateAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, input, Guid.NewGuid().ToString(), default)).Status);
        Assert.Equal(404, (await repo.ReadAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, group.Id, default)).Status);
        Assert.Empty(Value<NormalGroupPageFact>(await repo.ListAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, null, 20, default)).Items);
        Assert.Equal(409, (await repo.CloseAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id,
            new(true, "Cannot complete without actual final results"), Guid.NewGuid().ToString(), group.Version, default)).Status);
        Assert.Equal(409, (await repo.CreateAsync(source.Pm, UserRoleCode.ProjectManager, source.Project,
            input, Guid.NewGuid().ToString(), default)).Status);
        var immutable = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NormalGroupingContexts SET RoadPart='OTHER' WHERE Id={first.Context}"));
        Assert.Equal(53317, immutable.Number);
        var downgrade = await Assert.ThrowsAsync<SqlException>(() => db.Database.GetService<IMigrator>()
            .MigrateAsync("20261219212317_FieldPointGrantCapabilities"));
        Assert.Equal(53322, downgrade.Number);
        // EF commits eligible empty later migrations before the populated legacy guard stops downgrade.
        // Restore the current schema before exercising the current runtime; the guarded group remains intact.
        Assert.Equal(2, await db.Set<NormalDispatchGroupMember>().CountAsync(x => x.GroupId == group.Id));
        await db.Database.MigrateAsync();
        var taskCount = await db.FieldInspectionTasks.CountAsync();
        var dispatch = new NormalGroupDispatchInput(source.Crew, [await Assignment(db, source, first), await Assignment(db, second, other)]);
        var dispatchKey = Guid.NewGuid().ToString();
        if (condition == "assignment-denial")
        {
            var last = dispatch.Members.MaxBy(x => x.ItemId)!;
            var invalid = dispatch with
            {
                Members = dispatch.Members.Select(x => x.ItemId == last.ItemId
                ? x with { Assignment = x.Assignment with { Task = x.Assignment.Task with { DefectVersion = Convert.ToBase64String(new byte[8]) } } } : x).ToArray()
            };
            var denied = await repo.DispatchAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id, invalid,
                dispatchKey, group.Version, default);
            Assert.Equal(409, denied.Status); Assert.Equal("repair_source_conflict", denied.Code);
            Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
            Assert.False(await db.Set<NormalGroupDispatchIntent>().AnyAsync(x => x.GroupId == group.Id));
            Assert.Equal(2, await db.RepairItems.CountAsync(x => (x.Id == first.Item || x.Id == other.Item) && x.State == RepairItemState.ReadyToAssign));
            // The failed transaction has no success receipt; the same key can carry the corrected, unapplied request.
        }
        var intent = await repo.DispatchAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id, dispatch,
            dispatchKey, group.Version, default);
        Assert.Equal(201, intent.Status); var receipt = Value<NormalGroupDispatchReceipt>(intent);
        var applied = await repo.DispatchProgressAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id, receipt.IntentId, default);
        Assert.Equal(200, applied.Status); var progress = Value<NormalGroupDispatchProgress>(applied);
        Assert.Equal("COMMITTED", progress.State); Assert.All(progress.Steps, x => Assert.Equal("COMMITTED", x.State));
        foreach (var step in progress.Steps)
        {
            Assert.True(await db.Set<RepairFieldTaskBinding>().AnyAsync(x => x.Id == step.BindingId && x.ItemId == step.ItemId &&
                x.TaskId == step.TaskId && x.AssignmentId == step.AssignmentId && x.CrewId == source.Crew));
            Assert.True(await db.Set<RepairItemLifecycleEvent>().AnyAsync(x => x.ItemId == step.ItemId && x.BindingId == step.BindingId &&
                x.Kind == "ASSIGNED" && x.SourceVersion == step.SourceVersion));
        }
        var intentRewrite = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NormalGroupDispatchIntents SET CrewId={Guid.NewGuid()} WHERE Id={receipt.IntentId}"));
        Assert.Equal(53323, intentRewrite.Number);
        var stepRewrite = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NormalGroupDispatchSteps SET State='PENDING' WHERE IntentId={receipt.IntentId}"));
        Assert.Equal(53324, stepRewrite.Number);
        var prematureRelease = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NormalDispatchGroupMembers SET ActiveReservation=0 WHERE GroupId={group.Id}"));
        Assert.Equal(53321, prematureRelease.Number);
        var memberDelete = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM dbo.NormalDispatchGroupMembers WHERE GroupId={group.Id}"));
        Assert.Equal(53321, memberDelete.Number);
        var fakeCompletion = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.NormalDispatchGroups SET State='COMPLETED', ClosureReason='Cannot fake completion', ClosedAt={DateTimeOffset.UtcNow} WHERE Id={group.Id}"));
        Assert.Equal(53320, fakeCompletion.Number);
        var after = Value<NormalGroupFact>(await repo.ReadAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id, default));
        Assert.NotEqual(group.Version, after.Version); Assert.Equal(0, after.ConfirmedCount);
        Assert.All(after.Members, x => { Assert.Equal(source.Crew, x.CrewId); Assert.NotNull(x.TaskId); Assert.NotNull(x.AssignmentId); });
        var crewGroups = Value<NormalGroupPageFact>(await repo.ListAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, null, 20, default));
        Assert.Equal(group.Id, Assert.Single(crewGroups.Items).Id);
        Assert.Equal("ASSIGNED_MEMBERS_ONLY", crewGroups.Items[0].Visibility);
        Assert.Equal(taskCount + 2, await db.FieldInspectionTasks.CountAsync());
        Assert.True((await repo.DispatchAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id, dispatch, dispatchKey, group.Version, default)).Replayed);
        Assert.Equal(taskCount + 2, await db.FieldInspectionTasks.CountAsync());
        Assert.Equal(409, (await repo.CloseAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id,
            new(false, "Stale representation cannot cancel group"), Guid.NewGuid().ToString(), group.Version, default)).Status);
        var closed = await repo.CloseAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, group.Id,
            new(false, "Cancel coordination only; preserve actual assigned work"), Guid.NewGuid().ToString(), after.Version, default);
        Assert.Equal(200, closed.Status);
        Assert.Equal(2, await db.Set<NormalDispatchGroupMember>().CountAsync(x => x.GroupId == group.Id && !x.ActiveReservation));
        Assert.Equal(2, await db.RepairItems.CountAsync(x => (x.Id == first.Item || x.Id == other.Item) && x.State == RepairItemState.Assigned));
    }

    private sealed record Prepared(Guid Package, Guid Item, Guid Context);
    private static async Task<Prepared> Prepare(RoadGuardDbContext db, H4GenuineRepairSource.Source s, decimal meters, string method)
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
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == s.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var created = await Field(null, s.Pm, UserRoleCode.ProjectManager, "create", new FieldTaskCreateInput(s.Defect,
            defectVersion, null, "REPORTER", s.Route, s.Set, null, null, "PRE_MEASUREMENT", 4, "{}", "Owned measurement", s.Crew, DateTimeOffset.UtcNow.AddDays(1)));
        var taskId = JsonSerializer.SerializeToElement(created.Value, Json).GetProperty("id").GetGuid();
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
        defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == s.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var verification = await verify.VerifyAsync(s.Pm, UserRoleCode.ProjectManager, s.Project, s.Defect,
            new("CONFIRM", "FIELD", verifiedSource.Facts!.EvidenceIds, "Verified FIELD source", taskId, submission.Id, submission.ContentHash),
            Guid.NewGuid().ToString(), "\"" + defectVersion + "\"", null, default);
        Assert.Equal(200, verification.Status);
        var receipts = new IdempotencyOperationService(db); var repairs = new RepairWorkflowRepository(db, receipts, TimeProvider.System);
        defectVersion = Convert.ToBase64String(await db.Defects.Where(x => x.Id == s.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var package = await repairs.CreatePackageAsync(new(s.Pm, UserRoleCode.ProjectManager, s.Project,
            new(s.Defect, defectVersion, [new("FORMAL_REPAIR", true, new(s.Road, s.Route, s.Set, null, null, meters - .2m, meters + .2m, 0, 1), "Measured scope")], "Owned NORMAL"),
            Guid.NewGuid().ToString(), defectVersion), default);
        Assert.Equal(201, package.Status); var packageId = Assert.IsType<RepairPackageFact>(package.Value).Id;
        var obligation = await db.RepairObligations.SingleAsync(x => x.DefectId == s.Defect);
        var proposed = await repairs.ProposeItemAsync(new(s.Pm, UserRoleCode.ProjectManager, s.Project, packageId,
            new(obligation.Id, "NORMAL", "Approved " + method, "normal-checklist", "Measured proposal"), Guid.NewGuid().ToString(), package.Version!), default);
        Assert.Equal(201, proposed.Status); var item = Assert.IsType<RepairItemFact>(proposed.Value).Id;
        var approved = await repairs.ApproveItemAsync(new(s.Supervisor, UserRoleCode.Supervisor, s.Project, packageId, item,
            new("Approve pinned plan"), Guid.NewGuid().ToString(), proposed.Version!), default);
        Assert.Equal(201, approved.Status);
        var context = await Repo(db).ContextAsync(s.Supervisor, UserRoleCode.Supervisor, s.Project, packageId, item,
            new(null, submission.Id, submission.ContentHash, "CARRIAGEWAY", method, false, "Method compatible with approved plan"),
            Guid.NewGuid().ToString(), approved.Version!, default);
        Assert.True(context.Status == 201, $"context: {context.Status}/{context.Code}");
        return new(packageId, item, Value<NormalGroupingContext>(context).Id);
    }

    private static async Task<NormalGroupDispatchMemberInput> Assignment(RoadGuardDbContext db, H4GenuineRepairSource.Source s, Prepared item)
        => new(item.Item, Convert.ToBase64String(await db.RepairItems.Where(x => x.Id == item.Item).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync()),
            new(new(s.Defect, Convert.ToBase64String(await db.Defects.Where(x => x.Id == s.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync()),
                null, "REPORTER", s.Route, s.Set, null, null, "POST_REPAIR", 4, "{}", "Execute approved NORMAL", s.Crew, DateTimeOffset.UtcNow.AddDays(1)), null, "Group native assignment"));

    private static async Task<Guid> AdditionalDefect(RoadGuardDbContext db, H4GenuineRepairSource.Source s)
    {
        var now = DateTimeOffset.UtcNow;
        var file = await db.Files.AsNoTracking().FirstAsync(x => x.UploadedByUserId.HasValue && x.UploadedByUserId != s.Crew && x.MimeType == "image/jpeg");
        var upload = await db.UploadSessions.AsNoTracking().SingleAsync(x => x.FileId == file.Id);
        var reporter = file.UploadedByUserId!.Value;
        var report = Report.Create(Guid.NewGuid(), reporter, "Second owned NORMAL source", now,
            [VerifiedEvidenceReference.Create(Guid.NewGuid(), file.Id, Convert.ToBase64String(upload.RowVersion), reporter)]);
        var incident = IncidentCase.CreateUnassigned(Guid.NewGuid(), report.Id, now);
        incident.Triage(s.Project, CaseVerificationMethod.ExistingEvidence, "Owned source", now);
        db.AddRange(report, incident, new HuyCaseReportLink { Id = Guid.NewGuid(), CaseId = incident.Id, ReportId = report.Id, StartedAt = now });
        await db.SaveChangesAsync();
        var defect = await db.Defects.AsNoTracking().SingleAsync(x => x.Id == s.Defect);
        var accepted = await new CandidateDecisionRepository(db).SaveAcceptedAsync(s.Pm,
            CandidateSourceFacts.Create(CandidateSourceIdentity.Create(CandidateSourceKind.Report, report.Id, "owned-source"), s.Project, "owned-geometry"),
            CandidateDecisionKind.KeepNew, CandidateClassification.Create(s.Route, defect.DefectTypeCode, null, DefectSeverity.Low, null),
            null, null, null, "Separate actual defect; explicit KeepNew", null, default);
        return accepted.DefectId!.Value;
    }
}
