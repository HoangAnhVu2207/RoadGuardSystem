using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineWorkflowRepository
{
    private async Task<OfflineOperationResult> ApplyPointItemInTransactionAsync(OfflineWorkflowCommand command,
        StagedBatch staged, OfflineOperationAdmission admission, OfflineOperationData operation, OfflineSignedBatchData input,
        Dictionary<Guid, OfflineOperationResult> predecessors, Func<CancellationToken, Task> currentGuard, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null || pointCore is null) throw new OfflineAdmissionRejectedException(409, "point_adapter_not_ready");
        var caller = new FieldAdmissionContext(command.ActorId, command.Role, operation.OriginalActorId,
            admission.GrantId.HasValue ? "HANDOVER" : "SYNC", false, admission.GrantId, admission.Id);
        var validator = (fieldAdmission as IOfflinePointAdmissionValidator) ?? new OfflineAdmissionValidator(db, clock);
        var proof = await validator.ValidatePointAsync(operation, command.ProjectId, caller, token);
        var existing = await db.Set<OfflineOperationResult>().FromSqlInterpolated(
            $"SELECT * FROM [OfflineOperationResults] WITH (UPDLOCK,HOLDLOCK) WHERE [AdmissionId]={admission.Id} AND [DurableAck]=1")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (existing is not null)
        {
            if (existing.ProjectId != command.ProjectId || existing.OriginId != operation.OriginId || existing.EffectId != operation.EffectId)
                throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");
            await validator.GuardDurablePointEffectAsync(command.ProjectId, admission.BindingId, token);
            await currentGuard(token);
            return existing;
        }
        var prior = await (from result in db.Set<OfflineOperationResult>().AsNoTracking()
                           join original in db.Set<OfflineOperationAdmission>().AsNoTracking() on result.AdmissionId equals original.Id
                           where original.BindingId == admission.BindingId && original.ProjectId == command.ProjectId &&
                               result.ProjectId == command.ProjectId && result.OriginId == operation.OriginId &&
                               result.EffectId == operation.EffectId && result.DurableAck
                           orderby result.RecordedAt, result.Id
                           select result).FirstOrDefaultAsync(token);
        if (prior is not null)
        {
            await validator.GuardDurablePointEffectAsync(command.ProjectId, admission.BindingId, token);
            var replay = OfflineOperationResult.Record(Guid.NewGuid(), command.ProjectId, staged.Batch.Id, admission.Id,
                operation.OriginId, operation.EffectId, "REPLAYED", null, prior.TimeProvenance, prior.SyncLateness,
                prior.ClaimedFinishedAt, prior.VerifiedFinishedAt, prior.OutcomeJson, prior.ResourceVersion, clock.GetUtcNow());
            db.Add(replay); await db.SaveChangesAsync(token); await currentGuard(token); return replay;
        }
        await RequireUploadedEvidenceAsync(command.ProjectId, admission, operation, token);
        var expected = PredecessorVersion(operation, input.Operations, predecessors);
        if (expected is null)
        {
            if (operation.Point!.Action == "record") expected = operation.TaskVersion;
            else
            {
                var snapshotJson = await db.Set<OfflineTaskSnapshot>().AsNoTracking().Where(x => x.Id == operation.SnapshotId && x.ProjectId == command.ProjectId)
                    .Select(x => x.SnapshotJson).SingleAsync(token);
                using var snapshot = JsonDocument.Parse(snapshotJson);
                var point = snapshot.RootElement.GetProperty(operation.SchemaVersion == 4 ? OfflineFieldPolicyPointProtocol.SnapshotProperty : OfflineFieldPointProtocol.SnapshotProperty).GetProperty("points")
                    .EnumerateArray().SingleOrDefault(x => x.GetProperty("id").GetGuid() == operation.Point.PointId);
                expected = point.ValueKind == JsonValueKind.Object ? point.GetProperty("version").GetString() : null;
            }
        }
        if (string.IsNullOrEmpty(expected)) throw new OfflineAdmissionRejectedException(409, "point_dependency_required");
        var effect = await pointCore.ApplyInTransactionAsync(new(operation, command.ProjectId, command.ActorId, command.Role,
            proof, expected), token);
        if (effect.Status is not (200 or 201) || effect.Code is not null || effect.EffectId != operation.EffectId ||
            effect.CanonicalOriginId != operation.EffectId || effect.SafeOutcome is null || string.IsNullOrWhiteSpace(effect.ResourceVersion))
            throw new OfflineAdmissionRejectedException(effect.Code is null ? 409 : effect.Status,
                effect.Code ?? "offline_effect_identity_mismatch");
        var committed = OfflineOperationResult.Record(Guid.NewGuid(), command.ProjectId, staged.Batch.Id, admission.Id,
            operation.OriginId, effect.EffectId, "COMMITTED", null, "UNCERTAIN", "UNKNOWN",
            operation.Point!.Action == "finish" ? operation.Point.OccurredAt : null, null,
            JsonSerializer.Serialize(effect.SafeOutcome, Json), effect.ResourceVersion, clock.GetUtcNow());
        db.Add(committed); await db.SaveChangesAsync(token); await currentGuard(token); return committed;
    }
}
