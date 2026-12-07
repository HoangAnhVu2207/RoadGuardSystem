using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Idempotency;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Repairs;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Offline;

public sealed partial class ND01OriginalWindowSqlTests
{
    [Fact]
    public async Task LateClaimUpgradeIntegrityAtomicReceiptAndConcurrentDraftsPreserveFormalSources()
    {
        await using var db = sql.CreateDbContext(); var state = await Prepare(db); using var keys = state.Keys;
        var migrator = db.GetService<IMigrator>();
        var oldTask = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.Id == state.First.TaskId);
        await migrator.MigrateAsync("20261206200357_CrewFieldDiscovery");
        Assert.Equal(0, await db.Database.SqlQueryRaw<int>("SELECT COUNT(*) AS [Value] FROM sys.tables WHERE name IN ('RepairLateClaims','RepairLateClaimEntries')").SingleAsync());
        await migrator.MigrateAsync();
        Assert.Equal("20261207025648_RepairLateClaims", (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.False(db.Database.HasPendingModelChanges());
        var task = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.Id == oldTask.Id);
        Assert.Equal(oldTask.RowVersion, task.RowVersion); Assert.Equal(oldTask.TaskCode, task.TaskCode);
        var clock = new Clock(state.Expiry.AddSeconds(1));
        await AssertDenied(db, state, clock, "fast_track_offline_authority_not_activated");
        var scope = new RepairLateClaimScope(state.Source.Crew, UserRoleCode.RepairCrew, state.Source.Project, state.Package, state.Item, state.First.TaskId);
        var command = new RepairLateClaimCreateInput(state.Operation.OriginId, "Retained late declaration, not retrospective authorization");
        var key = Guid.NewGuid().ToString();
        RepairLateClaimRepository Repository(RoadGuardDbContext context) => new(context, new(context), new(context, new(context), clock), clock);
        // Simulate corrupted retained bytes in a rolled-back isolated SQL transaction. No source rewrite is retained.
        await using (var tx = await db.Database.BeginTransactionAsync())
        {
            await db.Database.ExecuteSqlRawAsync("DISABLE TRIGGER ALL ON dbo.OfflineSyncBatches");
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.OfflineSyncBatches SET AttachedPayloadHash={new string('a', 64)} WHERE ProjectId={scope.ProjectId}");
            // Receipt service owns its transaction, so test the internal source reader through its real async entry point.
            var type = typeof(RepairWorkflowRepository).Assembly.GetType("RoadGuardSystem.Repositories.Implementations.Repairs.RepairLateClaimSource")!;
            var read = type.GetMethod("ReadAsync", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
            var binding = await db.Set<RepairFieldTaskBinding>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
            var work = (Task)read.Invoke(null, [db, binding, state.Operation.OriginId, null, CancellationToken.None])!;
            await work;
            Assert.Null(work.GetType().GetProperty("Result")!.GetValue(work));
            await tx.RollbackAsync();
        }
        db.ChangeTracker.Clear();
        await using (var broken = sql.CreateDbContext(new RejectLateClaimReceipt()))
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => Repository(broken).CreateAsync(scope, command, key, default));
        }
        Assert.False(await db.Set<RepairLateClaim>().AnyAsync(x => x.ItemId == state.Item));
        Assert.False(await db.AuditLogs.AnyAsync(x => x.EventType.StartsWith("repair_late_claim_") && x.ActorUserId == state.Source.Crew));
        Assert.False(await db.IdempotencyRecords.AnyAsync(x => x.IdempotencyKey == key));
        async Task<RepairWorkflowResult> Create()
        {
            await using var context = sql.CreateDbContext();
            return await Repository(context).CreateAsync(scope, command, Guid.NewGuid().ToString(), default);
        }
        var race = await Task.WhenAll(Create(), Create());
        Assert.Equal(new[] { 201, 409 }, race.Select(x => x.Status).Order().ToArray());
        Assert.Equal("late_claim_exists", race.Single(x => x.Status == 409).Code);
        var head = await db.Set<RepairLateClaim>().AsNoTracking().SingleAsync(x => x.ItemId == state.Item);
        Assert.Equal(1, head.Revision); Assert.Equal("DRAFT", head.State);
        var failure = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"UPDATE dbo.RepairLateClaims SET State='ACCEPTED_RESULT_ONLY',Revision=Revision+1 WHERE Id={head.Id}"));
        Assert.Equal(51183, failure.Number);
        var entry = await db.Set<RepairLateClaimEntry>().AsNoTracking().SingleAsync(x => x.ClaimId == head.Id);
        var unrelated = Guid.NewGuid();
        var scopeError = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.RepairLateClaimEntries (Id,ClaimId,ProjectId,ActorId,PreviousEntryId,Kind,Reason,PayloadJson,SourceFactsJson,ContentHash,RecordedAt)
            SELECT {unrelated},ClaimId,ProjectId,ActorId,Id,'ACCEPT_RESULT',Reason,PayloadJson,SourceFactsJson,ContentHash,RecordedAt
            FROM dbo.RepairLateClaimEntries WHERE Id={entry.Id}
            """));
        Assert.Equal(51185, scopeError.Number);
        Assert.Equal(1, await db.Set<RepairLateClaimEntry>().CountAsync(x => x.ClaimId == head.Id));
        await AssertNoStart(db, state);
        Assert.Equal(state.Expiry, (await db.Set<RepairExecutionAuthorization>().AsNoTracking().SingleAsync(x => x.Id == state.Authorization)).ExpiresAt);
    }

    private sealed class RejectLateClaimReceipt : SaveChangesInterceptor
    {
        public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
            InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            if (eventData.Context!.ChangeTracker.Entries<IdempotencyRecord>().Any(x => x.State == EntityState.Added &&
                x.Entity.Operation.StartsWith("repair.late-claim.", StringComparison.Ordinal)))
                throw new InvalidOperationException("Injected late claim receipt failure");
            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }
}
