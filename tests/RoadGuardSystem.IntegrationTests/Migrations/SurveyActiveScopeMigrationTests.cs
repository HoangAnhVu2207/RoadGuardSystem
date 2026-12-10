using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.Repositories;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Migrations;

public sealed class SurveyActiveScopeMigrationTests : IAsyncLifetime
{
    private const string PreviousMigration = "20261207025648_RepairLateClaims";
    private const string SurveyScopeMigration = "20261210113525_SurveyPlanParallelActiveScopes";
    private readonly SqlServerTestFixture _fixture = new(createSpatialProbeSchema: false);

    public Task InitializeAsync() => _fixture.InitializeAsync();
    public Task DisposeAsync() => _fixture.DisposeAsync();

    [Fact]
    public async Task UpgradeAllowsParallelActivePlansAndRollbackPreservesThemWhenUniquenessWouldFail()
    {
        await using var db = new RoadGuardDbContext(new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer(_fixture.ConnectionString, sql => sql.UseNetTopologySuite()).Options);
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(PreviousMigration);
        var projectId = Guid.NewGuid();
        var roadId = Guid.NewGuid();
        var start = new DateTimeOffset(2027, 1, 1, 8, 0, 0, TimeSpan.Zero);
        db.Projects.Add(Project.Create(projectId, projectId.ToString(), "Survey index upgrade", null, null, null, null, start));
        db.RoadSections.Add(RoadSection.Create(roadId, projectId, "survey-index"));
        await db.SaveChangesAsync();

        var planIds = new List<Guid>();
        foreach (var type in new byte[] { 1, 2, 3 })
            planIds.Add(await InsertPlanAsync(db, projectId, roadId, type, 1, start));

        await migrator.MigrateAsync(SurveyScopeMigration);
        foreach (var type in new byte[] { 1, 2, 3 })
            planIds.Add(await InsertPlanAsync(db, projectId, roadId, type, 3, start.AddDays(1)));

        Assert.False(db.Database.HasPendingModelChanges());
        Assert.Equal(1, await CountActiveLookupIndexAsync(db));
        var recoverySql = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "rollback-survey-active-scope.sql"));
        var recoveryError = await Assert.ThrowsAsync<SqlException>(() => db.Database.ExecuteSqlRawAsync(recoverySql));
        Assert.Equal(1505, recoveryError.Number);
        var rollbackError = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(PreviousMigration));
        Assert.Equal(1505, rollbackError.Number);
        Assert.Equal(1, await CountActiveLookupIndexAsync(db));
        Assert.Equal(planIds.Order(), (await db.SurveyPlans.Where(row => row.ProjectId == projectId)
            .Select(row => row.Id).ToArrayAsync()).Order());

        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.SurveyPlans SET Status = 4 WHERE ProjectId = {projectId} AND Status = 3
            """);
        await db.Database.ExecuteSqlRawAsync(recoverySql);
        Assert.Equal(PreviousMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.Equal(0, await CountActiveLookupIndexAsync(db));
        var duplicateError = await Assert.ThrowsAsync<SqlException>(() => InsertPlanAsync(db, projectId, roadId, 1, 2, start.AddDays(2)));
        Assert.Equal(2601, duplicateError.Number);
        Assert.Equal(planIds.Count, await db.SurveyPlans.CountAsync(row => row.ProjectId == projectId));
    }

    private static async Task<Guid> InsertPlanAsync(RoadGuardDbContext db, Guid projectId, Guid roadId, byte type, byte status,
        DateTimeOffset start)
    {
        var id = Guid.NewGuid();
        var end = start.AddHours(1);
        const string requirements = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.SurveyPlans (Id, ProjectId, RoadSectionId, PlannedStartAt, PlannedEndAt, SurveyType, Status, OutputRequirements)
            VALUES ({id}, {projectId}, {roadId}, {start}, {end}, {type}, {status}, {requirements})
            """);
        return id;
    }

    private static Task<int> CountActiveLookupIndexAsync(RoadGuardDbContext db) => db.Database.SqlQueryRaw<int>("""
        SELECT COUNT(*) AS [Value] FROM sys.indexes
        WHERE object_id = OBJECT_ID('dbo.SurveyPlans') AND name = 'IX_SurveyPlans_ActiveScope' AND is_unique = 0 AND has_filter = 1
        """).SingleAsync();
}
