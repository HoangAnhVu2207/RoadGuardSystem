using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<OfflineOperationBinding?> PointExecutionBindingAsync(FieldRepairPoint point, Guid? origin, string kind,
        CancellationToken token)
    {
        if (!origin.HasValue) return null;
        return await (from binding in db.Set<OfflineOperationBinding>().AsNoTracking()
                      join entry in db.Set<FieldRepairPointEntry>().AsNoTracking() on binding.EffectId equals entry.Id
                      where binding.ProjectId == point.ProjectId && entry.ProjectId == point.ProjectId &&
                          binding.OriginId == origin && entry.OriginId == origin && entry.PointId == point.Id && binding.Kind == kind &&
                          entry.Kind == (kind == "POINT_START" ? "START" : "FINISH") &&
                          binding.TaskId == point.ParentTaskId && binding.AssignmentId == point.ParentAssignmentId &&
                          binding.OriginalActorId == point.CrewId && entry.ActorId == point.CrewId && entry.ContentHash == binding.CorePayloadHash
                      select binding).SingleOrDefaultAsync(token);
    }

    private async Task<FieldRepairPointView> PointViewAsync(FieldRepairPoint point, FieldDiscovery source, CancellationToken token)
    {
        var view = PointView(point, source);
        if (point.StartOriginId is null) return view;
        var start = await PointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", token);
        var finish = await PointExecutionBindingAsync(point, point.FinishOriginId, "POINT_FINISH", token);
        if (start is null && finish is null) return view;
        OfflineFieldPointPayload? Payload(OfflineOperationBinding? binding)
            => binding is null ? null : JsonSerializer.Deserialize<OfflineOperationData>(binding.EnvelopeJson, Json)?.Point;
        var basis = start is not null && (point.FinishOriginId is null || finish is not null) ? "OFFLINE_UNCERTAIN" : "MIXED_UNVERIFIED";
        return view with { ExecutionTimeBasis = basis, ClaimedStartedAt = Payload(start)?.OccurredAt, ClaimedFinishedAt = Payload(finish)?.OccurredAt };
    }
    private async Task PointOfflineAcceptanceAsync(FieldRepairPoint point, FastTrackOfflineAcceptance? acceptance, string reason,
        CancellationToken token)
    {
        var start = await PointExecutionBindingAsync(point, point.StartOriginId, "POINT_START", token);
        var finish = await PointExecutionBindingAsync(point, point.FinishOriginId, "POINT_FINISH", token);
        if (start is null && finish is null)
        {
            if (acceptance is not null) Deny(400, "point_offline_acceptance_not_applicable");
            return;
        }
        if (start is null || finish is null || start.SourceDeviceRegistrationId != finish.SourceDeviceRegistrationId) Deny(409, "point_mixed_transport_not_supported");
        if (acceptance is null || !acceptance.IsValid("ACCEPT", reason)) Deny(409, "point_offline_acceptance_required");
        var claimedStart = JsonSerializer.Deserialize<OfflineOperationData>(start.EnvelopeJson, Json)?.Point;
        var claimedFinish = JsonSerializer.Deserialize<OfflineOperationData>(finish.EnvelopeJson, Json)?.Point;
        if (claimedStart?.PointId != point.Id || claimedFinish?.PointId != point.Id ||
            claimedStart.OccurredAt is not DateTimeOffset from || claimedFinish.OccurredAt is not DateTimeOffset to ||
            point.OriginalWindowStartedAt is not DateTimeOffset root || point.OriginalWindowExpiresAt is not DateTimeOffset expiry ||
            point.StartedAt is not DateTimeOffset startReceived || point.FinishedAt is not DateTimeOffset finishReceived)
            Deny(409, "point_offline_time_bounds_unavailable");
        var reconciliation = FastTrackTimeReconciler.EvaluateFacts(point.OriginalWindowStartedAt, point.OriginalWindowExpiresAt,
            new(RepairTimeProvenance.Uncertain, null, point.StartedAt!.Value, claimedStart!.OccurredAt!.Value),
            new(RepairTimeProvenance.Uncertain, null, point.FinishedAt!.Value, claimedFinish!.OccurredAt!.Value), true);
        if (reconciliation.Status is not ("ADMISSIONS_IN_WINDOW" or "FINISH_RECEIVED_AFTER_WINDOW"))
            Deny(409, "point_offline_time_bounds_unavailable");
        if (reconciliation.Status == "FINISH_RECEIVED_AFTER_WINDOW" && acceptance!.Basis != FastTrackOfflineAcceptance.ReconciledPolicy)
            Deny(409, "point_offline_timing_exception_required");
        var ids = new[] { start.Id, finish.Id };
        var committed = await (from result in db.Set<OfflineOperationResult>().AsNoTracking()
                               join admission in db.Set<OfflineOperationAdmission>().AsNoTracking() on result.AdmissionId equals admission.Id
                               where ids.Contains(admission.BindingId) && admission.ProjectId == point.ProjectId &&
                                   result.ProjectId == point.ProjectId && result.DurableAck
                               select admission.BindingId).Distinct().CountAsync(token);
        if (committed != 2) Deny(409, "point_offline_receipt_required");
    }

}
