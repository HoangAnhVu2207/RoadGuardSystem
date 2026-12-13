using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.DTOs.Projects;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.IntegrationTests.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Projects;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Migrations;

public sealed class LegacySlabSnapshotMigrationTests : IAsyncLifetime
{
    private readonly IdentitySqlServerFixture sql = new();
    public Task InitializeAsync() => sql.InitializeAsync();
    public Task DisposeAsync() => sql.DisposeAsync();
    private const string Previous = "20261212154605_RouteGeometryRevisionSubmissions";
    private const string Current = "20261212163032_LegacySlabSnapshotCompatibility";
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);

    [Fact]
    public async Task UpgradeAdmitsActualWriterSnapshotWithoutRehashingAndBlocksUnsafeDowngrade()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        var layout = await WriterPlanAsync(db, source);
        var bytes = layout.SnapshotJson; var hash = layout.ContentHash;
        using var writerSnapshot = JsonDocument.Parse(bytes);
        var slab = writerSnapshot.RootElement.GetProperty("Slabs")[0].GetProperty("Key").GetString()!;
        var task = Task(source, layout.Id, slab);
        db.Add(task);
        var red = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(51133, Assert.IsType<SqlException>(red.InnerException).Number);
        db.Entry(task).State = EntityState.Detached;

        await migrator.MigrateAsync(Current);
        db.Add(task); await db.SaveChangesAsync();
        task.Transition(FieldInspectionTaskStatus.Accepted); await db.SaveChangesAsync();
        var wrong = Task(source, layout.Id, "not-a-captured-slab");
        db.Add(wrong);
        var denied = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(51133, Assert.IsType<SqlException>(denied.InnerException).Number);
        db.Entry(wrong).State = EntityState.Detached;
        var mutation = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE dbo.FieldInspectionTasks SET SlabId={"another-slab"} WHERE Id={task.Id}"));
        Assert.Equal(51132, mutation.Number);
        var down = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(Previous));
        Assert.Equal(53282, down.Number);
        await db.Entry(layout).ReloadAsync();
        Assert.Equal(bytes, layout.SnapshotJson); Assert.Equal(hash, layout.ContentHash);
        Assert.Contains(Current, await db.Database.GetAppliedMigrationsAsync());
        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(slab, (await db.FieldInspectionTasks.AsNoTracking().SingleAsync(x => x.Id == task.Id)).SlabId);
    }

    [Fact]
    public async Task HistoricalCamelSnapshotKeepsOriginalBytesAndSupportsSafeTriggerRoundTrip()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var original = await WriterPlanAsync(db, source);
        // A separate, newly inserted historical-format fixture. Never rewrite the writer's row.
        var layout = new PavementLayoutRevision
        {
            Id = Guid.NewGuid(),
            ProjectId = original.ProjectId,
            RouteVersionId = original.RouteVersionId,
            SegmentSetId = original.SegmentSetId,
            DefinitionJson = original.DefinitionJson,
            SnapshotJson = JsonSerializer.Serialize(JsonSerializer.Deserialize<PavementGeometryPreview>(original.SnapshotJson, Web), Web),
            ContentHash = original.ContentHash,
            CreatedBy = source.Pm,
            CreatedAt = DateTimeOffset.UtcNow
        };
        db.Add(layout); await db.SaveChangesAsync();
        var bytes = layout.SnapshotJson; var hash = layout.ContentHash;
        using var document = JsonDocument.Parse(bytes);
        var task = Task(source, layout.Id, document.RootElement.GetProperty("slabs")[0].GetProperty("key").GetString()!);
        db.Add(task); await db.SaveChangesAsync();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        task.Transition(FieldInspectionTaskStatus.Accepted); await db.SaveChangesAsync();
        await migrator.MigrateAsync(Current);
        await db.Entry(layout).ReloadAsync();
        Assert.Equal(bytes, layout.SnapshotJson); Assert.Equal(hash, layout.ContentHash);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private static FieldInspectionTask Task(H4GenuineRepairSource.Source source, Guid layout, string slab) => FieldInspectionTask.CreateOperational(
        Guid.NewGuid(), "LEGACY-" + Guid.NewGuid().ToString("N"), source.Project, source.Defect, null, "REPORTER", source.Route,
        source.Set, layout, slab, FieldInspectionPurpose.PreMeasurement, 1, "{}", "Owned legacy compatibility", DateTimeOffset.UtcNow.AddDays(1), source.Pm);

    private static async Task<PavementLayoutRevision> WriterPlanAsync(RoadGuardDbContext db, H4GenuineRepairSource.Source source)
    {
        var service = new PavementWorkflowService(new PavementWorkflowRepository(db, new IdempotencyOperationService(db), TimeProvider.System),
            new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System));
        var result = await service.ExecuteAsync(UserRoleCode.ProjectManager, new(source.Pm, source.Project, "plan-create", source.Route, source.Set,
            Input: new PavementPlanCreateInput(new(4, 10, [new(0, 20, 12)]), .1), Key: Guid.NewGuid().ToString()));
        Assert.Equal(201, result.Status);
        var id = ((JsonElement)result.Value!).GetProperty("id").GetGuid();
        return await db.Set<PavementLayoutRevision>().SingleAsync(x => x.Id == id);
    }
}
