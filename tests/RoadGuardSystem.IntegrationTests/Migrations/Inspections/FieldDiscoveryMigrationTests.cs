using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.IntegrationTests.Repairs;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Migrations.Inspections;

public sealed class FieldDiscoveryMigrationTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private const string PriorMigration = "20261128023637_SurveyWarrantySchedule";
    private const string DiscoveryMigration = "20261206200357_CrewFieldDiscovery";

    [Fact]
    public async Task UpgradePreservesExistingTaskAndRefusesDowngradeWithObservations()
    {
        await using var db = sql.CreateDbContext();
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var migrator = db.GetService<IMigrator>();

        // The genuine source fixture creates dependencies using the current model.
        // Revert the empty discovery schema before creating the existing task.
        await migrator.MigrateAsync(PriorMigration);
        Assert.Equal(PriorMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        var taskId = Guid.NewGuid();
        var assignmentId = Guid.NewGuid();
        var now = DateTimeOffset.UtcNow;
        var dueAt = now.AddDays(1);
        var taskCode = "MIG-" + taskId.ToString("N");
        const string measurementScope = "{}";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.FieldInspectionTasks (Id, TaskCode, ProjectId, DefectId, LifecycleVersion,
                TaskMode, SourceKind, SegmentSetId, Purpose, RoadSectionVersionId, RequiredMeasurementType,
                MeasurementScope, DueAt, Status, AssignedByUserId)
            VALUES ({taskId}, {taskCode}, {source.Project}, {source.Defect}, 2, 'MEASURE_ONLY', 'REPORTER',
                {source.Set}, {(byte)FieldInspectionPurpose.PreMeasurement}, {source.Route}, 1, {measurementScope},
                {dueAt}, {(byte)FieldInspectionTaskStatus.InProgress}, {source.Pm})
            """);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.FieldInspectionAssignments (Id, FieldInspectionTaskId, AssignedToUserId, AssignedByUserId,
                AssignedAt, Status)
            VALUES ({assignmentId}, {taskId}, {source.Crew}, {source.Pm}, {now},
                {(byte)FieldInspectionAssignmentStatus.Active})
            """);
        var priorVersion = await db.Database.SqlQuery<byte[]>($"""
            SELECT RowVersion AS [Value] FROM dbo.FieldInspectionTasks WHERE Id={taskId}
            """).SingleAsync();

        await migrator.MigrateAsync(DiscoveryMigration);
        Assert.Equal(DiscoveryMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.False(db.Database.HasPendingModelChanges());
        var task = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == taskId);
        Assert.Equal(taskCode, task.TaskCode);
        Assert.Equal(source.Defect, task.DefectId);
        Assert.Equal("REPORTER", task.SourceKind);
        Assert.Null(task.FieldDiscoveryId);
        Assert.Equal(priorVersion, task.RowVersion);
        var assignment = await db.FieldInspectionAssignments.AsNoTracking()
            .Where(row => row.Id == assignmentId)
            .Select(row => new { row.FieldInspectionTaskId, row.AssignedToUserId, row.Status }).SingleAsync();
        Assert.Equal(taskId, assignment.FieldInspectionTaskId);
        Assert.Equal(source.Crew, assignment.AssignedToUserId);
        Assert.Equal(FieldInspectionAssignmentStatus.Active, assignment.Status);

        const string priorWriterInstructions = "Update in the prior task shape";
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.FieldInspectionTasks SET Instructions={priorWriterInstructions} WHERE Id={taskId}
            """);
        Assert.Equal(priorWriterInstructions, await db.FieldInspectionTasks.AsNoTracking()
            .Where(row => row.Id == taskId).Select(row => row.Instructions).SingleAsync());

        var observation = new FieldDiscovery(Guid.NewGuid(), source.Project, taskId, assignmentId, source.Crew,
            Guid.NewGuid(), now);
        db.Add(observation);
        await db.SaveChangesAsync();

        var failure = await Assert.ThrowsAsync<SqlException>(() => migrator.MigrateAsync(PriorMigration));
        Assert.Equal(51137, failure.Number);
        Assert.Equal(DiscoveryMigration, (await db.Database.GetAppliedMigrationsAsync()).Last());
        Assert.True(await db.Set<FieldDiscovery>().AsNoTracking().AnyAsync(row => row.Id == observation.Id));
        var executionGuards = await db.Database.SqlQueryRaw<string>("""
            SELECT [name] AS [Value] FROM sys.triggers WHERE is_disabled=0 AND
                ([name]='TR_FieldTaskStartOrigins_DiscoveryOnline' AND parent_id=OBJECT_ID('dbo.FieldTaskStartOrigins')
                OR [name]='TR_RepairExecutionStarts_DiscoveryAdmission' AND parent_id=OBJECT_ID('dbo.RepairExecutionStarts'))
            """).ToArrayAsync();
        Assert.Equal(2, executionGuards.Length);
    }
}
