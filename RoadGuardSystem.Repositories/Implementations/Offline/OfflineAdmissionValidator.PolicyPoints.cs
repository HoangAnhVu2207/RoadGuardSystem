using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;
namespace RoadGuardSystem.Repositories.Implementations.Offline;

public sealed partial class OfflineAdmissionValidator
{
    private async Task<OfflineFieldAdmissionFacts> ValidatePolicyPointCoreAsync(OfflineOperationData operation, Guid project,
        FieldAdmissionContext admission, bool continuation, CancellationToken token)
    {
        RequireTransaction();
        if (operation.SchemaVersion != 4 || operation.Point is not { } point || operation.Repair is not null ||
            operation.FieldAction is not null || operation.FieldStart is not null || operation.FieldSubmission is not null ||
            operation.TimeObservation is not null || operation.ClaimedFinishedAt is not null)
            throw new OfflineAdmissionRejectedException(400, "validation_error");
        OfflineFieldPolicyPointProtocol.ValidateShape(point, operation.Kind, operation.OriginId, operation.AssignmentId);
        var hash = OfflineFieldPolicyPointProtocol.CoreHash(operation.TaskId, operation.AssignmentId, operation.OriginalActorId, point);
        var proof = await ValidateCoreAsync(project, operation.TaskId, admission, operation.Kind, hash, null, operation, continuation, token)
            ?? throw new OfflineAdmissionRejectedException(403, "offline_admission_proof_unavailable");
        var snapshot = await _context.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == proof.SnapshotId && x.ProjectId == project, token);
        using var document = JsonDocument.Parse(snapshot.SnapshotJson);
        if (!document.RootElement.TryGetProperty(OfflineFieldPolicyPointProtocol.SnapshotProperty, out var authority) ||
            authority.GetProperty("schemaVersion").GetInt32() != 4 ||
            authority.GetProperty("snapshotId").GetGuid() != snapshot.Id ||
            authority.GetProperty("projectId").GetGuid() != project || authority.GetProperty("taskId").GetGuid() != operation.TaskId ||
            authority.GetProperty("assignmentId").GetGuid() != operation.AssignmentId ||
            authority.GetProperty("actorId").GetGuid() != operation.OriginalActorId ||
            authority.GetProperty("deviceRegistrationId").GetGuid() != snapshot.DeviceRegistrationId)
            throw new OfflineAdmissionRejectedException(409, "point_snapshot_source_unavailable");
        if (!await _context.Set<OfflineDeviceRegistration>().AnyAsync(x => x.Id == snapshot.DeviceRegistrationId &&
            x.ProjectId == project && x.RoleSnapshot == UserRoleCode.RepairCrew, token))
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        if (point.Action == "start" &&
            (authority.GetProperty("assignmentMode").GetString() != FieldPolicyPointRules.ConditionalRepair ||
             authority.GetProperty("policySetRevisionId").ValueKind != JsonValueKind.String ||
             authority.GetProperty("parentStartOriginId").ValueKind != JsonValueKind.String ||
             authority.GetProperty("windowExpiresAt").ValueKind != JsonValueKind.String))
            throw new OfflineAdmissionRejectedException(409, "point_snapshot_window_not_prepared");
        return proof;
    }
    private async Task<bool> HasDurablePolicyPointEffectAsync(OfflineOperationBinding binding, CancellationToken token)
    {
        var operation = JsonSerializer.Deserialize<OfflineOperationData>(binding.EnvelopeJson, Json)!;
        var point = operation.Point;
        if (point is null || OfflineFieldPolicyPointProtocol.Kind(point.Action) != binding.Kind) return false;
        if (!await (from result in _context.Set<OfflineOperationResult>().AsNoTracking()
                    join admission in _context.Set<OfflineOperationAdmission>().AsNoTracking() on result.AdmissionId equals admission.Id
                    where admission.BindingId == binding.Id && admission.ProjectId == binding.ProjectId &&
                        result.ProjectId == binding.ProjectId && result.OriginId == binding.OriginId &&
                        result.EffectId == binding.EffectId && result.DurableAck
                    select result.Id).AnyAsync(token)) return false;
        if (point.Action == "record")
            return await _context.Set<FieldPolicyPointExecution>().AnyAsync(x => x.Id == point.PointId &&
                x.ProjectId == binding.ProjectId && x.ParentTaskId == binding.TaskId && x.AssignmentId == binding.AssignmentId &&
                x.CrewId == binding.OriginalActorId && point.PointId == binding.EffectId, token);
        if (point.Action == "source")
            return await _context.Set<RoadGuardSystem.BusinessObjects.Inspections.FieldDiscoveryEntry>().AnyAsync(x =>
                x.Id == binding.EffectId && x.ProjectId == binding.ProjectId && x.ObservationId == point.PointId &&
                x.ActorId == binding.OriginalActorId && x.OriginId == binding.OriginId && x.ContentHash == binding.CorePayloadHash, token);
        var kind = point.Action switch
        {
            "assess" => "ASSESSMENT",
            "start" => "START",
            "finish" => "FINISH",
            "submit" => "SUBMISSION",
            "incident" => "INCIDENT",
            "normal-referral" => "NORMAL_REFERRAL",
            _ => ""
        };
        return await _context.Set<FieldPolicyPointEntry>().AnyAsync(x => x.Id == binding.EffectId &&
            x.ProjectId == binding.ProjectId && x.PointId == point.PointId && x.OriginId == binding.OriginId &&
            x.ActorId == binding.OriginalActorId && x.Kind == kind && x.ContentHash == binding.CorePayloadHash, token);
    }
}
