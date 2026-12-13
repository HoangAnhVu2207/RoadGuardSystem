using RoadGuardSystem.Repositories.Repairs;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Repairs;

public sealed class H4RepairProducingAdmissionSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly System.Text.Json.JsonSerializerOptions Json = new(System.Text.Json.JsonSerializerDefaults.Web);
    [Fact]
    public async Task ActualCurrentPmCreatesAnchoredPackageAndMandatoryPhysicalScopeFromGenuineReporterDefect()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var input = await PackageInput(db, source);
        var result = await Repo(db).CreatePackageAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            input, Guid.NewGuid().ToString(), input.DefectVersion), default);
        Assert.Equal(201, result.Status); var view = Assert.IsType<RepairPackageFact>(result.Value);
        db.ChangeTracker.Clear(); var package = await db.Set<RepairPackage>().Include(row => row.Obligations).SingleAsync(row => row.Id == view.Id);
        Assert.Equal(DefectStatus.Open, package.DefectStatusAtAnchor); Assert.False(package.IsComplete);
        Assert.Equal(source.Road, Assert.Single(package.Obligations).Scope.PhysicalRoadId);
        Assert.False(string.IsNullOrWhiteSpace(package.Obligations[0].Scope.LocationVersion));
        // The v1 frame includes explicit null pins. Omitting them would invalidate existing
        // obligations, coverage and signed snapshots even for a route-only project.
        var canonical = System.Text.Encoding.UTF8.GetBytes(
            $$"""{"routeVersionId":"{{source.Route}}","segmentSetId":"{{source.Set}}","layoutRevisionId":null,"slabId":null,"crsProfileRevisionId":null}""");
        var expectedFrame = "h4-frame-v1:" + Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(canonical)).ToLowerInvariant();
        Assert.Equal(expectedFrame, package.Obligations[0].Scope.LocationVersion);
        Assert.Equal(input.Obligations[0].Scope.FromMeters, package.Obligations[0].Scope.From);
    }

    [Fact]
    public async Task BodyPhysicalRoadCannotPartitionAnActualDefectIntoAnotherRoadIdentity()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var input = await PackageInput(db, source); var declared = input.Obligations[0];
        input = input with { Obligations = [declared with { Scope = declared.Scope with { PhysicalRoadId = Guid.NewGuid() } }] };
        var result = await Repo(db).CreatePackageAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            input, Guid.NewGuid().ToString(), input.DefectVersion), default);
        Assert.Equal(409, result.Status); Assert.False(await db.Set<RepairPackage>().AnyAsync(row => row.DefectId == source.Defect));
    }

    [Fact]
    public async Task CurrentCrewCannotUsePackageCreationToAppointItsOwnRepairAuthority()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var input = await PackageInput(db, source);
        var result = await Repo(db).CreatePackageAsync(new(source.Crew, UserRoleCode.RepairCrew, source.Project,
            input, Guid.NewGuid().ToString(), input.DefectVersion), default);
        Assert.Equal(403, result.Status); Assert.False(await db.Set<RepairPackage>().AnyAsync(row => row.DefectId == source.Defect));
    }

    [Fact]
    public async Task CurrentPmProposalPersistsExactPlanAndAwaitsActualNormalSupervisorApproval()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var package = await BarePackage(db, source); var input = new RepairItemProposeData(package.Obligations[0].Id,
            "NORMAL", "actual plan", "checklist-v1", "normal proposal");
        var result = await Repo(db).ProposeItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project,
            package.Id, input, Guid.NewGuid().ToString(), Version(db, package)), default);
        Assert.Equal(201, result.Status); var view = Assert.IsType<RepairItemFact>(result.Value);
        db.ChangeTracker.Clear(); var item = await db.Set<RepairItem>().SingleAsync(row => row.Id == view.Id);
        Assert.Equal(RepairItemState.AwaitingApproval, item.State); Assert.Equal(input.RepairPlan, item.RepairPlan);
        Assert.Equal(input.ChecklistVersion, item.ChecklistVersion); Assert.Null(item.ApprovedPlanHash);
        Assert.Equal(item.Id, (await db.Set<RepairObligation>().SingleAsync(row => row.Id == item.ObligationId)).CurrentRepairItemId);
        Assert.False(await db.Set<RepairFieldTaskBinding>().AnyAsync(row => row.ItemId == item.Id));
    }

    [Fact]
    public async Task ActualCurrentSupervisorApprovesPinnedNormalPlanWithoutCreatingCrewExecution()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var (package, item) = await StagedProposal(db, source, false);
        var result = await Repo(db).ApproveItemAsync(new(source.Supervisor, UserRoleCode.Supervisor, source.Project,
            package.Id, item.Id, new("actual Supervisor approval"), Guid.NewGuid().ToString(), Version(db, item)), default);
        Assert.Equal(201, result.Status); db.ChangeTracker.Clear(); var saved = await db.Set<RepairItem>().SingleAsync(row => row.Id == item.Id);
        Assert.Equal(RepairItemState.ReadyToAssign, saved.State); Assert.Equal(saved.ProposalPlanHash, saved.ApprovedPlanHash);
        Assert.Equal(source.Supervisor, saved.ApprovedBy); Assert.False(await db.Set<RepairFieldTaskBinding>().AnyAsync(row => row.ItemId == item.Id));
    }

    [Fact]
    public async Task ActualCurrentPmAssignsApprovedNormalItemToCurrentCrewAndCompleteNativeBinding()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var (package, item) = await StagedProposal(db, source, true);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var task = new RepairFieldTaskData(source.Defect, defectVersion, null, "REPORTER", source.Route, source.Set,
            null, null, "POST_REPAIR", 1, "{}", null, source.Crew, DateTimeOffset.UtcNow.AddDays(1));
        var result = await Repo(db).AssignItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package.Id,
            item.Id, new(task, null, "actual initial assignment"), Guid.NewGuid().ToString(), Version(db, item)), default);
        Assert.Equal(201, result.Status); var view = Assert.IsType<RepairTaskBindingFact>(result.Value);
        db.ChangeTracker.Clear(); var binding = await db.Set<RepairFieldTaskBinding>().SingleAsync(row => row.ItemId == item.Id);
        Assert.Equal(view.TaskId, binding.TaskId); Assert.Equal(view.AssignmentId, binding.AssignmentId);
        Assert.Null(binding.AuthorizationId); Assert.Null(binding.PolicyRevisionId);
        Assert.Equal(binding.Id, (await db.Set<RepairItem>().SingleAsync(row => row.Id == item.Id)).CurrentBindingId);
        var native = await db.FieldInspectionTasks.SingleAsync(row => row.Id == binding.TaskId);
        Assert.Equal("NORMAL", native.TaskMode); Assert.Equal(item.Id, native.RepairItemId);
        Assert.Equal(source.Crew, (await db.FieldInspectionAssignments.SingleAsync(row => row.Id == binding.AssignmentId)).AssignedToUserId);
    }

    [Fact]
    public async Task ActualCurrentPmAssignsApprovedNormalItemWhenGenuineReporterDefectIsVerified()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var defect = await db.Defects.SingleAsync(row => row.Id == source.Defect);
        db.Entry(defect).Property(row => row.Status).CurrentValue = DefectStatus.Verified;
        await db.SaveChangesAsync();
        var (package, item) = await StagedProposal(db, source, true);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var task = new RepairFieldTaskData(source.Defect, defectVersion, null, "REPORTER", source.Route, source.Set,
            null, null, "POST_REPAIR", 1, "{}", null, source.Crew, DateTimeOffset.UtcNow.AddDays(1));

        var result = await Repo(db).AssignItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package.Id,
            item.Id, new(task, null, "actual verified-defect assignment"), Guid.NewGuid().ToString(), Version(db, item)), default);

        Assert.Equal(201, result.Status);
        var view = Assert.IsType<RepairTaskBindingFact>(result.Value);
        db.ChangeTracker.Clear();
        var native = await db.FieldInspectionTasks.SingleAsync(row => row.Id == view.TaskId);
        Assert.Equal("NORMAL", native.TaskMode);
        Assert.Equal(FieldInspectionPurpose.PostRepair, native.Purpose);
        Assert.Equal(item.Id, native.RepairItemId);
    }

    [Fact]
    public async Task RejectedReporterDefectCannotCreateRepairBinding()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var (package, item) = await StagedProposal(db, source, true);
        var defect = await db.Defects.SingleAsync(row => row.Id == source.Defect);
        db.Entry(defect).Property(row => row.Status).CurrentValue = DefectStatus.Rejected;
        await db.SaveChangesAsync();
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var task = new RepairFieldTaskData(source.Defect, defectVersion, null, "REPORTER", source.Route, source.Set,
            null, null, "POST_REPAIR", 1, "{}", null, source.Crew, DateTimeOffset.UtcNow.AddDays(1));

        var result = await Repo(db).AssignItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package.Id,
            item.Id, new(task, null, "rejected defect must fail"), Guid.NewGuid().ToString(), Version(db, item)), default);

        Assert.Equal(409, result.Status);
        Assert.Equal("repair_anchor_not_ready", result.Code);
        Assert.False(await db.Set<RepairFieldTaskBinding>().AnyAsync(row => row.ItemId == item.Id));
    }

    [Fact]
    public async Task StaleRepairItemVersionCannotCreateVerifiedDefectBinding()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var defect = await db.Defects.SingleAsync(row => row.Id == source.Defect);
        db.Entry(defect).Property(row => row.Status).CurrentValue = DefectStatus.Verified;
        await db.SaveChangesAsync();
        var (package, item) = await StagedProposal(db, source, true);
        var defectVersion = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        var task = new RepairFieldTaskData(source.Defect, defectVersion, null, "REPORTER", source.Route, source.Set,
            null, null, "POST_REPAIR", 1, "{}", null, source.Crew, DateTimeOffset.UtcNow.AddDays(1));

        var result = await Repo(db).AssignItemAsync(new(source.Pm, UserRoleCode.ProjectManager, source.Project, package.Id,
            item.Id, new(task, null, "stale assignment must fail"), Guid.NewGuid().ToString(), Convert.ToBase64String(new byte[8])), default);

        Assert.Equal(409, result.Status);
        Assert.Equal("concurrency_conflict", result.Code);
        Assert.False(await db.Set<RepairFieldTaskBinding>().AnyAsync(row => row.ItemId == item.Id));
    }

    [Fact]
    public async Task GlobalSupervisorWithoutMembershipReadsApprovesAndRetainsResourceStateAndReplayGuards()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var (package, item) = await StagedProposal(db, source, false);
        var proposalVersion = Version(db, item);
        await db.ProjectMembers.Where(x => x.UserId == source.Supervisor).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        var repo = Repo(db);
        var detail = await repo.ReadItemAsync(source.Supervisor, UserRoleCode.Supervisor,
            source.Project, package.Id, item.Id, false, default);
        Assert.Equal(200, detail.Status);
        var proposal = Assert.IsType<RepairItemFact>(detail.Value);
        Assert.Equal(item.RepairPlan, proposal.RepairPlan);
        Assert.Equal(item.ChecklistVersion, proposal.ChecklistVersion);
        Assert.Equal(item.ProposalPlanHash, proposal.ProposalPlanHash);
        Assert.Null(proposal.ApprovedPlanHash);
        Assert.Null(proposal.CurrentBinding);
        Assert.Equal(404, (await repo.ReadItemAsync(source.Supervisor, UserRoleCode.Supervisor,
            Guid.NewGuid(), package.Id, item.Id, false, default)).Status);
        var command = new RepairItemApprovalCommand(source.Supervisor, UserRoleCode.Supervisor, source.Project,
            package.Id, item.Id, new("global Supervisor approval"), Guid.NewGuid().ToString(), proposalVersion);
        Assert.Equal(404, (await repo.ApproveItemAsync(command with { PackageId = Guid.NewGuid() }, default)).Status);
        Assert.Equal(409, (await repo.ApproveItemAsync(command with { ExpectedItemVersion = Convert.ToBase64String(new byte[8]) }, default)).Status);
        Assert.Equal(201, (await repo.ApproveItemAsync(command, default)).Status);
        Assert.Equal(200, (await repo.ApproveItemAsync(command, default)).Status);
        await using var reloaded = sql.CreateDbContext();
        var history = await Repo(reloaded).ReadItemAsync(source.Pm, UserRoleCode.ProjectManager,
            source.Project, package.Id, item.Id, true, default);
        Assert.Equal(200, history.Status);
        var approved = Assert.IsType<RepairHistoryFact>(history.Value).Item;
        Assert.Equal(proposal.RepairPlan, approved.RepairPlan);
        Assert.Equal(proposal.ProposalPlanHash, approved.ApprovedPlanHash);
        var head = Convert.ToBase64String(await db.RepairItems.AsNoTracking().Where(x => x.Id == item.Id)
            .Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        Assert.Equal(409, (await repo.ApproveItemAsync(command with { Key = Guid.NewGuid().ToString(), ExpectedItemVersion = head }, default)).Status);
        Assert.Equal(403, (await repo.CreatePackageAsync(new(source.Supervisor, UserRoleCode.Supervisor, source.Project,
            await PackageInput(db, source), Guid.NewGuid().ToString(), head), default)).Status);
        Assert.False(await db.ProjectMembers.AnyAsync(x => x.UserId == source.Supervisor));
        await db.Users.Where(x => x.Id == source.Supervisor).ExecuteUpdateAsync(x => x.SetProperty(u => u.Status, UserStatus.Suspended));
        Assert.Equal(403, (await repo.ApproveItemAsync(command, default)).Status);
        Assert.Equal(403, (await repo.ApproveItemAsync(command with { Input = new("changed payload") }, default)).Status);
    }

    [Fact]
    public async Task GlobalSupervisorRelatedReadsWorkWithoutMembershipWhilePmStillNeedsMembership()
    {
        await using var db = sql.CreateDbContext(); var source = await H4GenuineRepairSource.Seed(db, sql);
        var (package, item) = await StagedProposal(db, source, false);
        await db.ProjectMembers.Where(x => x.UserId == source.Supervisor).ExecuteDeleteAsync();
        db.ChangeTracker.Clear();
        Assert.Equal(200, (await new RoadCoverageRepository(db, TimeProvider.System)
            .ReadAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project, default)).Status);
        Assert.NotNull(await new RoadGuardSystem.Repositories.Projects.ProjectLifecycleRepository(db, TimeProvider.System)
            .ReadAsync(source.Supervisor, source.Project, default));
        var filters = new RoadGuardSystem.BusinessObjects.PersistenceFacts.Reporting.ReportingFiltersFact();
        Assert.Equal(200, (await new RoadGuardSystem.Repositories.Implementations.Reporting.DefectStatisticsRepository(db, TimeProvider.System)
            .ReadAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project, filters, default)).Status);
        Assert.NotNull(await new RoadGuardSystem.Repositories.Implementations.Reporting.ReportingRepository(db)
            .CaptureCaseDefectAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project, filters));
        Assert.NotNull(await new RoadGuardSystem.Repositories.Implementations.Reporting.CurrentRepairFactsRepository(db, TimeProvider.System)
            .CaptureAsync(source.Supervisor, source.Project, new(), default));
        Assert.Equal(409, (await new RepairEligibilityRepository(db, TimeProvider.System).ReadAsync(
            new(source.Supervisor, UserRoleCode.Supervisor, source.Project, package.Id, item.Id), default)).Status);
        Assert.Equal(404, (await new RepairSafetyRepository(db, new IdempotencyOperationService(db), TimeProvider.System)
            .ReadAsync(source.Supervisor, UserRoleCode.Supervisor, source.Project, package.Id, item.Id, Guid.NewGuid(), default)).Status);
        var exports = new RoadGuardSystem.Repositories.Exports.ExportRepository(db, new IdempotencyOperationService(db), TimeProvider.System);
        var exportQuery = new RoadGuardSystem.Repositories.Exports.ExportSourceAuthorityQuery(source.Project,
            [new("RepairItem", item.Id)], true, null);
        // Global reporting remains readable, but does not grant general project export authority.
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project, exportQuery, default));
        var scoped = exportQuery with { HasAvailableRepairMetric = false, ScopedRepairDossier = true };
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project, scoped, default));
        var version = Convert.ToBase64String(await db.RepairItems.Where(i => i.Id == item.Id)
            .Select(i => EF.Property<byte[]>(i, "RowVersion")).SingleAsync());
        Assert.Equal(201, (await Repo(db).ApproveItemAsync(new(source.Supervisor, UserRoleCode.Supervisor,
            source.Project, package.Id, item.Id, new("Exact effective plan approval"), Guid.NewGuid().ToString(), version), default)).Status);
        Assert.True(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project, scoped, default));
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project, exportQuery, default));
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project,
            scoped with { RepairSources = [new("RepairItem", Guid.NewGuid())] }, default));
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, Guid.NewGuid(), exportQuery, default));
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Supervisor, source.Project,
            exportQuery with { RepairSources = [new("RepairItem", Guid.NewGuid())] }, default));
        await db.ProjectMembers.Where(x => x.UserId == source.Pm).ExecuteDeleteAsync();
        Assert.Equal(403, (await Repo(db).ReadItemAsync(source.Pm, UserRoleCode.ProjectManager,
            source.Project, package.Id, item.Id, false, default)).Status);
        Assert.Equal(403, (await new RoadCoverageRepository(db, TimeProvider.System)
            .ReadAsync(source.Pm, UserRoleCode.ProjectManager, source.Project, default)).Status);
        Assert.False(await exports.CanReadSnapshotSourcesAsync(source.Pm, source.Project, exportQuery, default));
    }

    private static RepairWorkflowRepository Repo(RoadGuardDbContext db) => new(db, new IdempotencyOperationService(db), TimeProvider.System);
    private static string Version<T>(RoadGuardDbContext db, T entity) where T : class
        => Convert.ToBase64String(db.Entry(entity).Property<byte[]>("RowVersion").CurrentValue!);
    private static async Task<RepairPackageCreateData> PackageInput(RoadGuardDbContext db, H4GenuineRepairSource.Source source)
    {
        var version = Convert.ToBase64String(await db.Defects.Where(row => row.Id == source.Defect)
            .Select(row => EF.Property<byte[]>(row, "RowVersion")).SingleAsync());
        return new(source.Defect, version, [new("FORMAL_REPAIR", true,
            new(source.Road, source.Route, source.Set, null, null, 1, 2, 0, 1), "mandatory repair")], "actual package proposal");
    }
    private static async Task<RepairPackage> BarePackage(RoadGuardDbContext db, H4GenuineRepairSource.Source source)
    {
        var obligation = RepairObligation.Create(Guid.NewGuid(), source.Project, source.Defect, RepairObligationKind.FormalRepair,
            true, RepairActualScope.Create(Guid.NewGuid(), source.Road, "h4-frame-v1:" + Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new
                {
                    routeVersionId = source.Route,
                    segmentSetId = (Guid?)source.Set,
                    layoutRevisionId = (Guid?)null,
                    slabId = (string?)null,
                    crsProfileRevisionId = (Guid?)null
                },
                    Json))).ToLowerInvariant(),
                "actual road", 1, 2, 0, 1));
        var package = RepairPackage.Create(Guid.NewGuid(), source.Project, source.Defect, [obligation]);
        db.Add(package); db.Entry(package).Property(row => row.DefectStatusAtAnchor).CurrentValue = DefectStatus.Open;
        await db.SaveChangesAsync(); return package;
    }
    private static async Task<(RepairPackage Package, RepairItem Item)> StagedProposal(RoadGuardDbContext db,
        H4GenuineRepairSource.Source source, bool approved)
    {
        var package = await BarePackage(db, source); var now = DateTimeOffset.UtcNow;
        var item = RepairItem.ProposeWithPlan(Guid.NewGuid(), package.Obligations[0], RepairMode.Normal, source.Pm,
            UserRoleCode.ProjectManager, now, new("actual plan", "checklist-v1"));
        if (approved) item.Approve(source.Supervisor, UserRoleCode.Supervisor, now);
        package.AddItem(item); db.Entry(package).Property<long>("MutationRevision").CurrentValue++;
        await db.SaveChangesAsync(); db.Entry(package.Obligations[0]).Property(row => row.CurrentRepairItemId).CurrentValue = item.Id;
        await db.SaveChangesAsync(); return (package, item);
    }
}
