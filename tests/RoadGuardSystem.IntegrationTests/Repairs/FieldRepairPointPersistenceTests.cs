using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.TestFixtures;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Repairs;

public sealed class FieldRepairPointPersistenceTests : IAsyncLifetime
{
    private const string Previous = "20261212163032_LegacySlabSnapshotCompatibility";
    private readonly IdentitySqlServerFixture sql = new(new SqlServerTestFixture(_ => null, createSpatialProbeSchema: false));
    public Task InitializeAsync() => sql.InitializeAsync();
    public Task DisposeAsync() => sql.DisposeAsync();

    [Fact]
    public async Task PointWindowUsesActualParentOriginAndEarlierGrantExpiryWithoutRenewal()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        var first = prepared.First;
        var root = first.VerifiedOriginalAt!.Value;
        var grantId = await Grant(db, source.Pm, source.Project, source.Road, source.Route, source.Set,
            first, prepared.Authorization, root.AddHours(26));
        var observation = new FieldDiscovery(Guid.NewGuid(), source.Project, first.TaskId, first.AssignmentId,
            source.Crew, Guid.NewGuid(), DateTimeOffset.UtcNow);
        db.Add(observation); await db.SaveChangesAsync();
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            var grant = await db.Set<FieldDiscoveryGrant>().SingleAsync(x => x.Id == grantId);
            var result = await FieldPointWindowResolver.ResolveAsync(db, observation, grant, default);
            Assert.Null(result.MissingReason); Assert.NotNull(result.Window);
            Assert.Equal(first.Id, result.Window!.ParentStartOriginId);
            Assert.Equal(root, result.Window.OriginalStartAt);
            Assert.Equal(prepared.Expiry, result.Window.ExpiresAt);
            Assert.True(result.Window.Allows(root.AddHours(23)));
            Assert.False(result.Window.Allows(root.AddHours(24)));
            await tx.CommitAsync();
        }
        var shortId = await Grant(db, source.Pm, source.Project, source.Road, source.Route, source.Set,
            first, prepared.Authorization, root.AddHours(2));
        await using var shortTx = await db.Database.BeginTransactionAsync();
        var shorter = await db.Set<FieldDiscoveryGrant>().SingleAsync(x => x.Id == shortId);
        var limited = await FieldPointWindowResolver.ResolveAsync(db, observation, shorter, default);
        Assert.Null(limited.MissingReason);
        Assert.Equal(root.AddHours(2), limited.Window!.ExpiresAt);
        await shortTx.CommitAsync();
    }

    [Fact]
    public async Task OfflineClaimWithNoVerifiedRootCannotAcquireWindowFromServerReceipt()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect),
            condition: "unverified-first");
        using var keys = prepared.Keys;
        var first = prepared.First;
        Assert.Null(first.VerifiedOriginalAt);
        var grantId = await Grant(db, source.Pm, source.Project, source.Road, source.Route, source.Set,
            first, prepared.Authorization, first.ServerReceivedAt.AddHours(26));
        var observation = new FieldDiscovery(Guid.NewGuid(), source.Project, first.TaskId, first.AssignmentId,
            source.Crew, Guid.NewGuid(), DateTimeOffset.UtcNow);
        db.Add(observation); await db.SaveChangesAsync();
        await using var tx = await db.Database.BeginTransactionAsync();
        var grant = await db.Set<FieldDiscoveryGrant>().SingleAsync(x => x.Id == grantId);
        var result = await FieldPointWindowResolver.ResolveAsync(db, observation, grant, default);
        Assert.Null(result.Window); Assert.Equal("POINT_PARENT_TIME_UNVERIFIED", result.MissingReason);
        await tx.CommitAsync();
        var retained = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleAsync(x => x.Id == prepared.Authorization);
        Assert.Null(retained.ExpiresAt); Assert.Null(retained.VerifiedStartedAt);
    }

    private static async Task<Guid> Grant(RoadGuardDbContext db, Guid pm, Guid project, Guid road, Guid route, Guid set,
        FieldTaskStartOrigin first, Guid authorizationId, DateTimeOffset end)
    {
        var authorization = await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleAsync(x => x.Id == authorizationId);
        var segment = await db.RoadSegments.AsNoTracking().SingleAsync(x => x.SegmentSetId == set);
        var assigned = await db.FieldInspectionAssignments.AsNoTracking().Where(x => x.Id == first.AssignmentId).Select(x => x.AssignedAt).SingleAsync();
        var receipts = new IdempotencyOperationService(db);
        var repository = new FieldDiscoveryRepository(db, receipts, new RepairWorkflowRepository(db, receipts, TimeProvider.System), TimeProvider.System);
        var result = await repository.CreateGrantAsync(pm, UserRoleCode.ProjectManager, project, first.TaskId,
            new(first.AssignmentId, authorization.PolicyRevisionId, segment.Id,
                new(road, route, set, null, null, 5, 6, 0, 1), "Explicit synthetic discovery capability",
                assigned, end), Guid.NewGuid().ToString(), default);
        Assert.Equal(201, result.Status);
        return ((System.Text.Json.JsonElement)result.Value!).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task TwoPointsPersistUnderOriginalTaskAndAppendOnlyHistoryBlocksDestructiveDowngrade()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        var before = await db.FieldInspectionTasks.CountAsync();
        var now = DateTimeOffset.UtcNow;
        var firstObservation = new FieldDiscovery(Guid.NewGuid(), source.Project, prepared.First.TaskId,
            prepared.First.AssignmentId, source.Crew, Guid.NewGuid(), now);
        var secondObservation = new FieldDiscovery(Guid.NewGuid(), source.Project, prepared.First.TaskId,
            prepared.First.AssignmentId, source.Crew, Guid.NewGuid(), now);
        db.AddRange(firstObservation, secondObservation); await db.SaveChangesAsync();
        var first = FieldRepairPoint.Record(firstObservation.Id, source.Project, prepared.First.TaskId,
            prepared.First.AssignmentId, source.Crew, now);
        var second = FieldRepairPoint.Record(secondObservation.Id, source.Project, prepared.First.TaskId,
            prepared.First.AssignmentId, source.Crew, now);
        db.AddRange(first, second); await db.SaveChangesAsync();
        var entry = FieldRepairPointEntry.Create(Guid.NewGuid(), first, Guid.NewGuid(), source.Crew,
            "ASSESSMENT", "{\"source\":\"owned-synthetic\"}", new string('a', 64), now);
        db.Add(entry); await db.SaveChangesAsync();
        first.Assess(entry.Id, source.Crew); await db.SaveChangesAsync();
        var version = first.RowVersion.ToArray();
        var definition = await db.Database.SqlQuery<string>($"SELECT OBJECT_DEFINITION(OBJECT_ID('dbo.TR_FieldRepairPoints_Context')) AS [Value]").SingleAsync();
        Assert.Contains("o.VerifiedOriginalAt IS NULL", definition);
        Assert.True(await db.Set<FieldRepairPoint>().AsNoTracking().AnyAsync(x => x.Id == first.Id));
        var forgedStart = prepared.First.VerifiedOriginalAt!.Value.AddMinutes(-1);
        var forgedEnd = forgedStart.AddHours(24);
        var forgedOrigin = Guid.NewGuid();
        var clockForgery = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.FieldRepairPoints SET ParentStartOriginId={prepared.First.Id}, StartOriginId={forgedOrigin}, StartedAt={now}, OriginalWindowStartedAt={forgedStart}, OriginalWindowExpiresAt={forgedEnd} WHERE Id={first.Id}"));
        Assert.Equal(53306, clockForgery.Number);
        Assert.Equal(8, version.Length);
        Assert.Equal(before, await db.FieldInspectionTasks.CountAsync());
        Assert.Equal(2, await db.Set<FieldRepairPoint>().CountAsync(row => row.ParentTaskId == prepared.First.TaskId));
        Assert.Null(second.LatestAssessmentId);
        var immutable = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.FieldRepairPointEntries SET PayloadJson='{{}}' WHERE Id={entry.Id}"));
        Assert.Equal(53309, immutable.Number);
        var delete = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"DELETE FROM dbo.FieldRepairPoints WHERE Id={second.Id}"));
        Assert.Equal(53301, delete.Number);
        var crossPoint = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.FieldRepairPoints SET LatestAssessmentId={entry.Id} WHERE Id={second.Id}"));
        Assert.Equal(547, crossPoint.Number);
        var downgrade = await Assert.ThrowsAsync<SqlException>(() => db.Database.GetService<IMigrator>().MigrateAsync(Previous));
        Assert.Equal(53311, downgrade.Number);
        Assert.Contains("20261219202254_FieldRepairPoints", await db.Database.GetAppliedMigrationsAsync());
        db.ChangeTracker.Clear();
        var retained = await db.Set<FieldRepairPoint>().SingleAsync(row => row.Id == first.Id);
        Assert.Equal(version, retained.RowVersion);
        Assert.Equal(entry.Id, retained.LatestAssessmentId);
        Assert.Equal(before, await db.FieldInspectionTasks.CountAsync());
        Assert.False(db.Database.HasPendingModelChanges());
    }

    [Fact]
    public async Task EmptyPointSchemaRoundTripPreservesExistingProjectAndMatchesFinalModel()
    {
        await using var db = sql.CreateDbContext();
        var id = Guid.NewGuid();
        db.Add(Project.Create(id, id.ToString(), "Owned pre-point project", null, null, null, null, DateTimeOffset.UtcNow));
        await db.SaveChangesAsync();
        var migrator = db.Database.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        Assert.True(await db.Projects.AnyAsync(row => row.Id == id));
        Assert.DoesNotContain("20261219202254_FieldRepairPoints", await db.Database.GetAppliedMigrationsAsync());
        await migrator.MigrateAsync();
        Assert.True(await db.Projects.AnyAsync(row => row.Id == id));
        Assert.Empty(await db.Set<FieldRepairPoint>().ToArrayAsync());
        Assert.False(db.Database.HasPendingModelChanges());
    }
}
