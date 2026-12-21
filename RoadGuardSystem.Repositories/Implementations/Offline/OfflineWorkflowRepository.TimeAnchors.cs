using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineWorkflowRepository
{
    internal const string AnchorOperation = "h5.offline.time-anchor-create.v1";

    private async Task<OfflineDeviceRegistration> GuardAnchorDeviceAsync(OfflineWorkflowCommand command, CancellationToken token)
    {
        if (command.Input is not OfflineTimeAnchorInput input || input.DeviceRegistrationId == Guid.Empty ||
            input.Unit != "MILLISECONDS" || !OfflineTimeEvaluator.ContinuityShape(input.ContinuityKind, input.ContinuityValue))
            throw new ArgumentException("A registered device and supported monotonic contract are required.");
        if (command.Action == "time-anchor-create" && input.RequestSentMonotonicMilliseconds is < 0)
            throw new OfflineAdmissionRejectedException(400, "validation_error");
        var device = await db.Set<OfflineDeviceRegistration>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == input.DeviceRegistrationId && x.ProjectId == command.ProjectId, token);
        if (device is null) throw new OfflineAdmissionRejectedException(404, "not_found");
        if (device.ActorId != command.ActorId || device.RoleSnapshot != command.Role)
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        if (await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.DeviceRegistrationId == device.Id, token))
            throw new OfflineAdmissionRejectedException(409, "offline_key_revoked");
        return device;
    }

    private async Task<(Guid Id, object Value)> IssueAnchorAsync(OfflineWorkflowCommand command, DateTimeOffset observed, CancellationToken token)
    {
        var device = await GuardAnchorDeviceAsync(command, token); var input = (OfflineTimeAnchorInput)command.Input!;
        var issued = clock.GetUtcNow();
        if (issued < observed) throw new OfflineAdmissionRejectedException(409, "server_clock_order_invalid");
        var anchor = new OfflineTimeAnchor(Guid.NewGuid(), 1, command.ProjectId, command.ActorId, device.Id,
            device.DeviceId, device.Revision, device.KeyFingerprint, observed, issued,
            input.RequestSentMonotonicMilliseconds, input.Unit, input.ContinuityKind, input.ContinuityValue, "");
        anchor = anchor with { Version = Digest(JsonSerializer.Serialize(anchor, Json)) };
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, issued, "offline_time_anchor_issued",
            "OfflineDeviceRegistration", device.Id, null, JsonSerializer.Serialize(anchor, Json),
            "Server observation only; no task authority or verified original event time.", "h5.offline.time.v1", anchor.Id, ["timeAnchor"]));
        // ExecuteSerializableAsync stores this exact server-owned source in its durable receipt.
        return (anchor.Id, anchor);
    }

    internal static async Task<OfflineTimeAnchor?> StoredAnchorAsync(RoadGuardDbContext context, Guid project, Guid id, CancellationToken token)
    {
        var receipt = await context.IdempotencyRecords.AsNoTracking().SingleOrDefaultAsync(x =>
            x.Operation == AnchorOperation && x.ProjectId == project && x.OperationId == id, token);
        if (receipt is null) return null;
        var anchor = JsonSerializer.Deserialize<OfflineTimeAnchor>(receipt.OutcomeJson, Json);
        if (anchor is null || anchor.SchemaVersion != 1 || anchor.Id != id || anchor.ProjectId != project || anchor.ActorId != receipt.ActorUserId ||
            anchor.Version != Digest(JsonSerializer.Serialize(anchor with { Version = "" }, Json))) return null;
        return anchor;
    }

    private async Task<OfflineWorkflowFact> ReadAnchorAsync(OfflineWorkflowCommand command, CancellationToken token)
    {
        var anchor = await StoredAnchorAsync(db, command.ProjectId, command.ResourceId!.Value, token);
        if (anchor is null) return new(404, "not_found");
        if (anchor.ActorId != command.ActorId) return new(403, "access_forbidden");
        await GuardAnchorDeviceAsync(command with
        {
            Input = new OfflineTimeAnchorInput(anchor.DeviceRegistrationId,
            anchor.RequestSentMonotonicMilliseconds, anchor.Unit, anchor.ContinuityKind, anchor.ContinuityValue)
        }, token);
        return new(200, Value: anchor);
    }

    private async Task<OfflineTimeAssessment?> AssessTimeAsync(Guid project, OfflineDeviceRegistration source,
        OfflineOperationData operation, CancellationToken token)
    {
        if (operation.SchemaVersion == 1) return null; // Legacy receipts and admission JSON stay byte-compatible.
        var observation = operation.TimeObservation;
        OfflineTimeAnchor? anchor = null;
        var allowed = true;
        if (observation is not null)
        {
            anchor = await StoredAnchorAsync(db, project, observation.AnchorId, token);
            if (anchor is null || anchor.Version != observation.AnchorVersion || anchor.DeviceRegistrationId != source.Id ||
                anchor.ActorId != operation.OriginalActorId || anchor.DeviceId != operation.SourceDeviceId ||
                anchor.DeviceRevision != source.Revision || anchor.KeyFingerprint != source.KeyFingerprint)
                throw new OfflineAdmissionRejectedException(409, "offline_time_anchor_invalid");
            allowed = !await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.DeviceRegistrationId == source.Id, token);
        }
        OfflineTimeObservation? previous = null;
        if (operation.Repair?.Finish is { } finish)
        {
            var prior = await db.Set<OfflineOperationBinding>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.ProjectId == project && x.EffectId == finish.ExecutionStartId && x.Kind == "REPAIR_EXECUTION_START" &&
                x.TaskId == operation.TaskId && x.AssignmentId == operation.AssignmentId && x.RepairResourceId == operation.Repair.ResourceId &&
                x.OriginalActorId == operation.OriginalActorId && x.SourceDeviceRegistrationId == source.Id, token);
            if (prior is not null) previous = JsonSerializer.Deserialize<OfflineOperationData>(prior.EnvelopeJson, Json)?.TimeObservation;
        }
        return new OfflineTimeEvaluator(clock).Evaluate(anchor, observation, allowed,
            operation.Repair?.Start?.ClaimedAt ?? operation.Repair?.Finish?.ClaimedAt ?? default,
            previous, operation.Kind == "REPAIR_EXECUTION_FINISH");
    }
}
