using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Migrations;

public sealed class RouteGeometryRevisionMigrationTests : IAsyncLifetime
{
    private const string Previous = "20261210212228_FieldRepairLocationWarnings";
    private const string Current = "20261212154605_RouteGeometryRevisionSubmissions";
    private readonly SqlServerTestFixture fixture = new(_ => null, createSpatialProbeSchema: false);
    public Task InitializeAsync() => fixture.InitializeAsync();
    public Task DisposeAsync() => fixture.DisposeAsync();

    [Fact]
    public async Task UpgradePreservesConfirmedHistoryAndBlocksUnsafeDowngrade()
    {
        await using var db = Context();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        var (project, road) = await SeedAsync(db);
        var original = await DraftAsync(db, project, road);
        original.Submit(Guid.NewGuid(), DateTimeOffset.UtcNow);
        original.Confirm(road);
        await db.SaveChangesAsync();
        var bytes = original.RowVersion.ToArray();

        await migrator.MigrateAsync(Current);
        Assert.False(db.Database.HasPendingModelChanges());
        await db.Entry(original).ReloadAsync();
        Assert.Equal(bytes, original.RowVersion);
        var second = await DraftAsync(db, project, road);
        second.Submit(Guid.NewGuid(), DateTimeOffset.UtcNow);
        await db.SaveChangesAsync();
        var competing = await DraftAsync(db, project, road);
        competing.Submit(Guid.NewGuid(), DateTimeOffset.UtcNow);
        var conflict = await Assert.ThrowsAsync<DbUpdateException>(() => db.SaveChangesAsync());
        Assert.Equal(2601, Assert.IsType<SqlException>(conflict.InnerException).Number);
        db.Entry(competing).State = EntityState.Detached;
        second.Confirm(road);
        await db.SaveChangesAsync();

        var error = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(Previous));
        Assert.Equal(53281, error.Number);
        Assert.Contains(Current, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(2, await db.Set<RoadGeometryDraft>().CountAsync(x => x.ProjectId == project && x.SubmittedAt != null));
        Assert.All(await db.Set<RoadGeometryDraft>().AsNoTracking().Where(x => x.ProjectId == project && x.SubmittedAt != null).ToArrayAsync(),
            x => Assert.Equal("CONFIRMED", x.Status));
        Assert.Equal(1, await db.Database.SqlQueryRaw<int>("""
            SELECT COUNT(*) AS [Value] FROM sys.indexes WHERE object_id = OBJECT_ID('dbo.RoadGeometryDrafts')
            AND name = 'UX_RoadGeometryDrafts_ProjectSubmission' AND filter_definition LIKE '%Status%'
            """).SingleAsync());
    }

    [Fact]
    public async Task SafeRoundTripPreservesPopulatedSingleDossier()
    {
        await using var db = Context();
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(Previous);
        var (project, road) = await SeedAsync(db);
        var draft = await DraftAsync(db, project, road);
        draft.Submit(Guid.NewGuid(), DateTimeOffset.UtcNow);
        draft.Confirm(road);
        await db.SaveChangesAsync();
        var original = draft.RowVersion.ToArray();
        await migrator.MigrateAsync(Current);
        await migrator.MigrateAsync(Previous);
        await db.Entry(draft).ReloadAsync();
        Assert.Equal(original, draft.RowVersion);
        Assert.Equal("CONFIRMED", draft.Status);
        Assert.DoesNotContain(Current, await db.Database.GetAppliedMigrationsAsync());
        Assert.Equal(1, await db.Set<RoadGeometryDraft>().CountAsync(x => x.ProjectId == project));
        await migrator.MigrateAsync(Current);
        Assert.False(db.Database.HasPendingModelChanges());
    }

    private RoadGuardDbContext Context() => new(new DbContextOptionsBuilder<RoadGuardDbContext>()
        .UseSqlServer(fixture.ConnectionString, sql => sql.UseNetTopologySuite()).Options);

    private static async Task<(Guid Project, Guid Road)> SeedAsync(RoadGuardDbContext db)
    {
        var project = Guid.NewGuid(); var road = Guid.NewGuid();
        db.AddRange(Project.Create(project, project.ToString(), "Owned width migration", null, null, null, null, DateTimeOffset.UtcNow),
            RoadSection.Create(road, project, "width-index"));
        await db.SaveChangesAsync();
        return (project, road);
    }

    private static async Task<RoadGeometryDraft> DraftAsync(RoadGuardDbContext db, Guid project, Guid road)
    {
        var draft = RoadGeometryDraft.Create(project, road, "width", null, "{}", "[]", null, Guid.NewGuid());
        db.Add(draft);
        await db.SaveChangesAsync();
        return draft;
    }
}
