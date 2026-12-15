using System.Text;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.IntegrationTests.Infrastructure;
using RoadGuardSystem.IntegrationTests.Repairs;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Offline;
using RoadGuardSystem.Repositories.Offline;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Services.Authorization;
using RoadGuardSystem.Services.Offline;
using Xunit;

namespace RoadGuardSystem.IntegrationTests.Offline;

public sealed class CrewOnlineAcceptanceSqlTests(IdentitySqlServerFixture sql) : IClassFixture<IdentitySqlServerFixture>
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly OfflineWorkflowAlgorithms Algorithms = OfflineContractMapping.RepositoryAlgorithms;

    [Fact]
    public async Task SignedOfflineAcceptanceCannotUnlockItsDependentStart()
    {
        await using var db = sql.CreateDbContext();
        var scenario = await SeedAsync(db, includeStart: true);

        var result = await scenario.ExecuteAsync("sync", scenario.Batch);

        Assert.Equal(200, result.Status);
        var batch = Assert.IsType<OfflineBatchFact>(result.Value);
        var acceptance = Assert.Single(batch.Items, item => item.OriginId == scenario.Batch.Operations[0].OriginId);
        Assert.False(acceptance.DurableAcknowledgment);
        Assert.Equal("field_accept_online_required", acceptance.Code);
        var dependentStart = Assert.Single(batch.Items, item => item.OriginId == scenario.Batch.Operations[1].OriginId);
        Assert.Equal("dependency_not_committed", dependentStart.Code);
        Assert.Equal(FieldInspectionTaskStatus.NewAssigned,
            await db.FieldInspectionTasks.Where(row => row.Id == scenario.Task.Id).Select(row => row.Status).SingleAsync());
        Assert.False(await db.FieldInspectionTaskEvents.AnyAsync(row => row.TaskId == scenario.Task.Id && row.Kind == "ACCEPTED"));
        Assert.False(await db.Set<FieldInspectionOperationOrigin>().AnyAsync(row => row.TaskId == scenario.Task.Id));
    }

    [Fact]
    public async Task HistoricalAcceptanceReplaysItsStoredReceiptWithCurrentAuthorization()
    {
        await using var db = sql.CreateDbContext();
        var scenario = await SeedAsync(db, includeStart: false);
        var historical = await RetainHistoricalAcceptanceAsync(db, scenario);

        var replay = await scenario.ExecuteAsync("sync", scenario.Batch);

        Assert.Equal(200, replay.Status);
        var item = Assert.Single(Assert.IsType<OfflineBatchFact>(replay.Value).Items);
        Assert.True(item.DurableAcknowledgment);
        Assert.Equal(historical.EffectId, item.EffectId);
        Assert.Equal(historical.RecordedAt, item.ServerReceivedAt);
        Assert.Equal("retained", Assert.IsType<JsonElement>(item.Outcome).GetProperty("receipt").GetString());

        var newBatch = await scenario.ExecuteAsync("sync", scenario.ResignedBatch);
        Assert.Equal(200, newBatch.Status);
        var repeat = Assert.Single(Assert.IsType<OfflineBatchFact>(newBatch.Value).Items);
        Assert.False(repeat.DurableAcknowledgment);
        Assert.Equal("field_accept_online_required", repeat.Code);
        Assert.Equal(1, await db.Set<OfflineOperationResult>().CountAsync(row => row.OriginId == item.OriginId && row.DurableAck));
        Assert.Equal(1, await db.FieldInspectionTaskEvents.CountAsync(row => row.TaskId == scenario.Task.Id && row.Kind == "ACCEPTED"));

        var membership = await db.ProjectMembers.SingleAsync(row => row.ProjectId == scenario.Task.ProjectId &&
            row.UserId == scenario.Batch.Operations[0].OriginalActorId);
        membership.Status = ProjectMemberStatus.Ended;
        await db.SaveChangesAsync();
        Assert.Equal(403, (await scenario.ExecuteAsync("sync", scenario.Batch)).Status);
    }

    private async Task<Scenario> SeedAsync(RoadGuardDbContext db, bool includeStart)
    {
        var source = await H4GenuineRepairSource.Seed(db, sql);
        var now = DateTimeOffset.UtcNow;
        var task = FieldInspectionTask.CreateOperational(Guid.NewGuid(), Guid.NewGuid().ToString("N"),
            source.Project, source.Defect, null, "REPORTER", source.Route, source.Set, null, null,
            FieldInspectionPurpose.PreMeasurement, 1, "{}", null, now.AddDays(1), source.Pm);
        var assignment = FieldInspectionAssignment.Create(Guid.NewGuid(), task.Id, source.Crew, source.Pm,
            now, null, FieldInspectionAssignmentStatus.Active, null);
        var deviceId = Guid.NewGuid();
        using var keys = OfflineDeviceKeys.Generate(source.Crew, deviceId.ToString("D"));
        var device = OfflineDeviceRegistration.Register(Guid.NewGuid(), source.Project, source.Crew, deviceId,
            1, UserRoleCode.RepairCrew, keys.PublicKeys.EncryptionPublicKey, keys.PublicKeys.SigningPublicKey, now);
        db.AddRange(task, assignment, device);
        await db.SaveChangesAsync();
        var validator = new OfflineAdmissionValidator(db, TimeProvider.System);
        var field = new FieldInspectionWorkflowRepository(db, new IdempotencyOperationService(db),
            TimeProvider.System, validator, validator);
        var repository = new OfflineWorkflowRepository(db, TimeProvider.System, field, validator);
        var guard = new ProjectScopeGuard(new ProjectMembershipReadModel(db), TimeProvider.System);
        async Task<bool> Current(CancellationToken token) =>
            await guard.AuthorizeAsync(source.Crew, UserRoleCode.RepairCrew, source.Project, token) is not null;
        Task<OfflineWorkflowFact> Run(string action, object input) => repository.ExecuteAsync(
            new(source.Crew, UserRoleCode.RepairCrew, source.Project, action, input, null, Guid.NewGuid().ToString("N"), null),
            Algorithms, Current, default);

        var captured = await Run("snapshot-create", new OfflineSnapshotData(device.Id, task.Id));
        Assert.Equal(201, captured.Status);
        var snapshot = await db.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(row => row.TaskId == task.Id);
        var origin = Guid.NewGuid();
        var accept = new OfflineOperationInput(1, origin, origin, "FIELD_ACCEPT", source.Crew, deviceId,
            snapshot.Id, task.Id, assignment.Id, snapshot.TaskVersion, new string('0', 64), [], null,
            FieldAction: new("Queued acceptance"));
        accept = accept with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(accept) };
        OfflineOperationInput[] operations = [accept];
        if (includeStart)
        {
            var startOrigin = Guid.NewGuid();
            var start = new OfflineOperationInput(1, startOrigin, startOrigin, "FIELD_START", source.Crew, deviceId,
                snapshot.Id, task.Id, assignment.Id, snapshot.TaskVersion, new string('0', 64), [origin], null,
                FieldStart: new(startOrigin, now, deviceId));
            operations = [accept, start with { CorePayloadHash = OfflineWorkflowEngine.FieldCoreHash(start) }];
        }
        OfflineSignedBatchData SignBatch()
        {
            var batchId = Guid.NewGuid();
            var manifest = OfflineWorkflowEngine.CanonicalManifest(source.Project, batchId, device.Id,
                operations.Select(OfflineWorkflowEngine.Describe).ToArray());
            var signature = OfflinePackageAuthentication.SignClaim(manifest, keys);
            return Assert.IsType<OfflineSignedBatchData>(OfflineContractMapping.ToData("sync",
                new OfflineSignedBatchInput(batchId, device.Id, operations, signature)));
        }
        db.ChangeTracker.Clear();
        return new(task, now, SignBatch(), SignBatch(), Run);
    }

    private static async Task<OfflineOperationResult> RetainHistoricalAcceptanceAsync(RoadGuardDbContext db, Scenario scenario)
    {
        var input = scenario.Batch;
        var accept = Assert.Single(input.Operations);
        var task = await db.FieldInspectionTasks.SingleAsync(row => row.Id == scenario.Task.Id);
        var descriptor = Algorithms.Describe(accept);
        var manifest = Algorithms.CanonicalManifest(task.ProjectId, input.BatchId, input.SourceDeviceRegistrationId, [descriptor]);
        var attached = Algorithms.CanonicalAttachedPayload(input.BatchId, input.SourceDeviceRegistrationId, input.Operations, input.Signature);
        var batch = OfflineSyncBatch.ReceiveAuthenticated(Guid.NewGuid(), task.ProjectId, input.BatchId,
            input.SourceDeviceRegistrationId, accept.OriginalActorId, null, null, Encoding.UTF8.GetString(manifest),
            input.Signature, Encoding.UTF8.GetString(attached), scenario.ReceivedAt);
        var binding = OfflineOperationBinding.Bind(Guid.NewGuid(), task.ProjectId, accept.OriginId, accept.EffectId,
            accept.Kind, accept.CorePayloadHash, descriptor.EnvelopeHash, accept.OriginalActorId, input.SourceDeviceRegistrationId,
            task.Id, accept.AssignmentId, accept.SnapshotId, JsonSerializer.Serialize(accept, Json), scenario.ReceivedAt);
        var admission = OfflineOperationAdmission.Record(Guid.NewGuid(), task.ProjectId, batch.Id, binding.Id, accept.OriginalActorId,
            UserRoleCode.RepairCrew, null, "{}", scenario.ReceivedAt);
        task.Transition(FieldInspectionTaskStatus.Accepted);
        db.AddRange(batch, binding, admission,
            FieldInspectionTaskEvent.Create(accept.EffectId, task.ProjectId, task.Id, accept.AssignmentId, accept.OriginalActorId,
                "ACCEPTED", "Historical acceptance", scenario.ReceivedAt),
            FieldInspectionOperationOrigin.Create(accept.EffectId, task.ProjectId, accept.OriginId, accept.Kind,
                accept.CorePayloadHash, accept.OriginalActorId, accept.SourceDeviceId, task.Id, accept.EffectId, scenario.ReceivedAt));
        await db.SaveChangesAsync();
        var historical = OfflineOperationResult.Record(Guid.NewGuid(), task.ProjectId, batch.Id, admission.Id, accept.OriginId,
            accept.EffectId, "COMMITTED", null, "UNCERTAIN", "UNKNOWN", null, null, """{"receipt":"retained"}""",
            Convert.ToBase64String(task.RowVersion), scenario.ReceivedAt);
        db.Add(historical);
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();
        return historical;
    }

    private sealed record Scenario(FieldInspectionTask Task, DateTimeOffset ReceivedAt, OfflineSignedBatchData Batch,
        OfflineSignedBatchData ResignedBatch, Func<string, object, Task<OfflineWorkflowFact>> ExecuteAsync);
}
