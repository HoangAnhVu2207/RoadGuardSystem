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
    public async Task GuardDurablePointEffectAsync(Guid projectId, Guid bindingId, CancellationToken token)
    {
        RequireTransaction();
        var binding = await _context.Set<OfflineOperationBinding>().FromSqlInterpolated(
            $"SELECT * FROM [OfflineOperationBindings] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={bindingId} AND [ProjectId]={projectId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        if (binding is null || !binding.Kind.StartsWith("POINT_", StringComparison.Ordinal) ||
            !await HasDurableEffectAsync(binding, token))
            throw new OfflineAdmissionRejectedException(409, "point_durable_effect_unavailable");
    }

    public Task<OfflineFieldAdmissionFacts> ValidatePointAsync(OfflineOperationData operation, Guid projectId,
        FieldAdmissionContext admission, CancellationToken token)
        => ValidatePointCoreAsync(operation, projectId, admission, false, token);

    private async Task<OfflineFieldAdmissionFacts> ValidatePointCoreAsync(OfflineOperationData operation, Guid projectId,
        FieldAdmissionContext admission, bool committedCaptureContinuation, CancellationToken token)
    {
        RequireTransaction();
        if (operation.SchemaVersion == 4)
            return await ValidatePolicyPointCoreAsync(operation, projectId, admission, committedCaptureContinuation, token);
        if (operation.SchemaVersion != OfflineFieldPointProtocol.Version || operation.Point is not { } point ||
            operation.Repair is not null || operation.FieldAction is not null || operation.FieldStart is not null ||
            operation.FieldSubmission is not null || operation.TimeObservation is not null)
            throw new OfflineAdmissionRejectedException(400, "validation_error");
        OfflineFieldPointProtocol.ValidateShape(point, operation.Kind, operation.OriginId, operation.AssignmentId);
        var hash = OfflineFieldPointProtocol.CoreHash(operation.TaskId, operation.AssignmentId, operation.OriginalActorId, point);
        var proof = await ValidateCoreAsync(projectId, operation.TaskId, admission, operation.Kind, hash, null,
            operation, committedCaptureContinuation, token) ?? throw new OfflineAdmissionRejectedException(403, "offline_admission_proof_unavailable");
        var snapshot = await _context.Set<OfflineTaskSnapshot>().AsNoTracking().SingleAsync(x => x.Id == proof.SnapshotId && x.ProjectId == projectId, token);
        using var document = JsonDocument.Parse(snapshot.SnapshotJson);
        if (!document.RootElement.TryGetProperty(OfflineFieldPointProtocol.SnapshotProperty, out var authority) ||
            !authority.TryGetProperty("schemaVersion", out var version) || version.GetInt32() != OfflineFieldPointProtocol.Version ||
            authority.GetProperty("snapshotId").GetGuid() != snapshot.Id ||
            authority.GetProperty("taskId").GetGuid() != operation.TaskId ||
            authority.GetProperty("assignmentId").GetGuid() != operation.AssignmentId ||
            authority.GetProperty("actorId").GetGuid() != operation.OriginalActorId ||
            authority.GetProperty("deviceRegistrationId").GetGuid() != snapshot.DeviceRegistrationId)
            throw new OfflineAdmissionRejectedException(409, "point_snapshot_source_unavailable");
        var deviceRole = await _context.Set<OfflineDeviceRegistration>().AsNoTracking()
            .Where(x => x.Id == snapshot.DeviceRegistrationId && x.ProjectId == projectId).Select(x => x.RoleSnapshot).SingleAsync(token);
        if (deviceRole != UserRoleCode.RepairCrew) throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        Guid? grant = null;
        if (point.Action == "assess")
        {
            if (!point.Body.TryGetProperty("source", out var source) || source.ValueKind != JsonValueKind.Object)
                throw new OfflineAdmissionRejectedException(400, "validation_error");
            if (source.TryGetProperty("grantId", out var claimed) && claimed.ValueKind != JsonValueKind.Null)
            {
                if (claimed.ValueKind != JsonValueKind.String || !claimed.TryGetGuid(out var id) || id == Guid.Empty)
                    throw new OfflineAdmissionRejectedException(400, "validation_error");
                grant = id;
            }
        }
        else if (point.Action == "start")
        {
            var current = await _context.Set<FieldRepairPoint>().AsNoTracking().SingleOrDefaultAsync(x => x.Id == point.PointId && x.ProjectId == projectId, token)
                ?? throw new OfflineAdmissionRejectedException(409, "dependency_not_committed");
            var assessment = await _context.Set<FieldRepairPointEntry>().AsNoTracking().SingleOrDefaultAsync(x =>
                x.Id == current.LatestAssessmentId && x.PointId == point.PointId && x.ProjectId == projectId && x.Kind == "ASSESSMENT", token)
                ?? throw new OfflineAdmissionRejectedException(409, "dependency_not_committed");
            grant = JsonSerializer.Deserialize<FieldPointAssessmentInput>(assessment.PayloadJson, Json)?.Source.GrantId;
        }
        if (grant.HasValue)
        {
            var pins = authority.GetProperty("grants").EnumerateArray().Where(x => x.GetProperty("grant").GetProperty("id").GetGuid() == grant).ToArray();
            if (pins.Length != 1) throw new OfflineAdmissionRejectedException(409, "point_grant_not_pinned");
            if (point.Action == "start" && pins[0].GetProperty("windowExpiresAt").ValueKind == JsonValueKind.Null)
                throw new OfflineAdmissionRejectedException(409, "point_snapshot_window_not_prepared");
        }
        else if (point.Action == "start") throw new OfflineAdmissionRejectedException(409, "point_grant_not_pinned");
        return proof;
    }
    private async Task GuardPointCaptureReuseAsync(OfflineOperationData operation, OfflineEvidenceCaptureReference? capture,
        CancellationToken token)
    {
        if (operation.Point is null || capture is null) return;
        var original = await _context.Set<OfflineOperationBinding>().AsNoTracking().SingleAsync(x =>
            x.Id == capture.BindingId && x.ProjectId == capture.ProjectId, token);
        var originalOperation = JsonSerializer.Deserialize<OfflineOperationData>(original.EnvelopeJson, Json);
        var payload = originalOperation?.Point;
        if (payload is null || originalOperation!.SchemaVersion != operation.SchemaVersion || originalOperation.SourceDeviceId != operation.SourceDeviceId || payload.PointId != operation.Point.PointId || original.TaskId != operation.TaskId ||
            original.AssignmentId != operation.AssignmentId || original.OriginalActorId != operation.OriginalActorId)
            throw new OfflineAdmissionRejectedException(403, "evidence_access_forbidden");
        var from = payload.Captures.SingleOrDefault(x => x.CaptureOriginId == capture.CaptureOriginId);
        var to = operation.Point.Captures.SingleOrDefault(x => x.CaptureOriginId == capture.CaptureOriginId);
        if (from is null || to is null || JsonSerializer.Serialize(from, Json) != JsonSerializer.Serialize(to, Json))
            throw new OfflineAdmissionRejectedException(409, "origin_content_conflict");
    }

}
