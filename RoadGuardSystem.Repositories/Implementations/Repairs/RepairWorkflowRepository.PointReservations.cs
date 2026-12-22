using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    private enum PointReservationScope { Original, FormalAdmission, SameWork, ConfirmedOnly }

    internal static async Task<bool> SameWorkScopeConflictAsync(RoadGuardDbContext context, Guid project,
        RepairActualScope requested, Guid? defectId, Guid? sourceId, Guid excludePointId, CancellationToken token,
        bool finalizing = false)
    {
        if (defectId is null && sourceId is null) return true;
        var mode = finalizing ? PointReservationScope.ConfirmedOnly : PointReservationScope.SameWork;
        if (await PointScopeConflictAsync(context, project, requested, defectId, excludePointId,
                mode, sourceId, token) is not null)
            return true;
        if (defectId is null) return false;

        var obligations = await context.RepairObligations.AsNoTracking().Include(x => x.Scope)
            .Where(x => x.ProjectId == project && x.DefectId == defectId &&
                (x.Kind == RepairObligationKind.FormalRepair || x.Kind == RepairObligationKind.TemporarySafety &&
                 x.EffectiveResolutionDecisionId == null && x.SafetyResolutionId == null))
            .ToArrayAsync(token);
        return FormalRepairScopeAdmission.Evaluate(requested, obligations) is not null ||
            obligations.Any(x => x.Kind == RepairObligationKind.TemporarySafety &&
                requested.Compare(x.Scope) != RepairScopeComparison.Disjoint);
    }

    internal static Task<string?> FormalPointScopeConflictAsync(RoadGuardDbContext context, Guid project,
        RepairActualScope requested, Guid defectId, CancellationToken token)
        => PointScopeConflictAsync(context, project, requested, defectId, null, PointReservationScope.FormalAdmission, null, token);

    internal static Task<string?> PointScopeConflictAsync(RoadGuardDbContext context, Guid project, RepairActualScope requested,
        Guid? defectId, Guid? excludePointId, CancellationToken token)
        => PointScopeConflictAsync(context, project, requested, defectId, excludePointId, PointReservationScope.Original, null, token);

    // Uses the same project/physical-road transaction lock as native formal scopes and discovery START.
    // A point's immutable started assessment is a real reservation; no fake native task/item/decision is created.
    private static async Task<string?> PointScopeConflictAsync(RoadGuardDbContext context, Guid project, RepairActualScope requested,
        Guid? defectId, Guid? excludePointId, PointReservationScope admission, Guid? sourceId, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null) throw new InvalidOperationException("Point scope comparison requires the caller-owned transaction.");
        var acceptedSources = context.Set<FieldDiscovery>().AsNoTracking().Where(source => source.ProjectId == project &&
            (source.State == "KEEP_NEW" || source.State == "LINK_EXISTING") && source.DefectId == defectId);
        var started = from point in context.Set<FieldRepairPoint>().AsNoTracking()
                      join entry in context.Set<FieldRepairPointEntry>().AsNoTracking() on point.LatestAssessmentId equals (Guid?)entry.Id
                      join parent in context.FieldInspectionTasks.AsNoTracking() on point.ParentTaskId equals parent.Id
                      where point.ProjectId == project && parent.ProjectId == project && entry.ProjectId == project &&
                          entry.PointId == point.Id && entry.Kind == "ASSESSMENT" && point.StartOriginId != null &&
                          (admission != PointReservationScope.ConfirmedOnly || point.State == "CONFIRMED") &&
                          point.State != "NORMAL_REQUIRED" && point.State != "SOURCE_REJECTED" &&
                          (excludePointId == null || point.Id != excludePointId) &&
                          (point.State == "CONFIRMED"
                              ? defectId != null && point.ConfirmedDefectId == defectId
                              : admission != PointReservationScope.SameWork || sourceId != null && point.Id == sourceId ||
                                defectId != null && acceptedSources.Any(source => source.Id == point.Id))
                      select new { point.State, entry.PayloadJson, parent.CrsProfileRevisionId };
        await foreach (var row in started.AsAsyncEnumerable().WithCancellation(token))
        {
            var assessment = JsonSerializer.Deserialize<FieldPointAssessmentInput>(row.PayloadJson, Json)
                ?? throw new InvalidOperationException("Started point assessment is unavailable.");
            var physical = assessment.Source.Scope ?? throw new InvalidOperationException("Started point has no pinned actual scope.");
            if (physical.PhysicalRoadId != requested.PhysicalRoadId) continue;
            var frame = "h4-frame-v1:" + SourceHash(new
            {
                routeVersionId = physical.RouteVersionId,
                physical.SegmentSetId,
                physical.LayoutRevisionId,
                physical.SlabId,
                crsProfileRevisionId = row.CrsProfileRevisionId
            });
            var existing = RepairActualScope.Create(Guid.NewGuid(), physical.PhysicalRoadId, frame, "Pinned point scope",
                physical.FromMeters, physical.ToMeters, physical.OffsetFromMeters, physical.OffsetToMeters);
            if (requested.Compare(existing) != RepairScopeComparison.Disjoint)
                return row.State == "CONFIRMED" ? "completed_scope_conflict" : "field_point_active_scope_conflict";
        }
        var offlineStarts = from binding in context.Set<OfflineOperationBinding>().AsNoTracking()
                            join entry in context.Set<FieldPolicyPointEntry>().AsNoTracking() on binding.EffectId equals entry.Id
                            where binding.ProjectId == project && entry.ProjectId == project && binding.Kind == "POINT_START" &&
                                entry.Kind == "START" && entry.OriginId == binding.OriginId &&
                                entry.ActorId == binding.OriginalActorId && entry.ContentHash == binding.CorePayloadHash
                            select new { entry.PointId, binding.OriginId, binding.TaskId, binding.AssignmentId, binding.OriginalActorId };
        var policyStarted = from point in context.Set<FieldPolicyPointExecution>().AsNoTracking()
                            join entry in context.Set<FieldPolicyPointEntry>().AsNoTracking() on point.LatestAssessmentId equals (Guid?)entry.Id
                            join parent in context.FieldInspectionTasks.AsNoTracking() on point.ParentTaskId equals parent.Id
                            where point.ProjectId == project && entry.ProjectId == project && entry.PointId == point.Id &&
                                entry.Kind == "ASSESSMENT" && point.StartOriginId != null &&
                                (admission != PointReservationScope.ConfirmedOnly || point.State == "CONFIRMED") &&
                                point.State != "NORMAL_REQUIRED" && point.State != "SOURCE_REJECTED" &&
                                (excludePointId == null || point.Id != excludePointId) &&
                                (point.State == "CONFIRMED"
                                    ? defectId != null && point.DefectId == defectId
                                    : admission == PointReservationScope.Original ||
                                      admission == PointReservationScope.FormalAdmission && offlineStarts.Any(start =>
                                          start.PointId == point.Id && start.OriginId == point.StartOriginId &&
                                          start.TaskId == point.ParentTaskId && start.AssignmentId == point.AssignmentId &&
                                          start.OriginalActorId == point.CrewId) ||
                                      sourceId != null && point.SourceId == sourceId ||
                                      defectId != null && (point.DefectId == defectId ||
                                          acceptedSources.Any(source => source.Id == point.SourceId)))
                            select new { point.State, entry.PayloadJson, parent.CrsProfileRevisionId };
        await foreach (var row in policyStarted.AsAsyncEnumerable().WithCancellation(token))
        {
            using var document = JsonDocument.Parse(row.PayloadJson);
            var physical = document.RootElement.GetProperty("facts").GetProperty("scope")
                .Deserialize<RoadGuardSystem.Repositories.Repairs.RepairActualScopeData>(Json)
                ?? throw new InvalidOperationException("Started policy point has no pinned scope.");
            if (physical.PhysicalRoadId != requested.PhysicalRoadId) continue;
            var frame = "h4-frame-v1:" + SourceHash(new
            {
                routeVersionId = physical.RouteVersionId,
                physical.SegmentSetId,
                physical.LayoutRevisionId,
                physical.SlabId,
                crsProfileRevisionId = row.CrsProfileRevisionId
            });
            var existing = RepairActualScope.Create(Guid.NewGuid(), physical.PhysicalRoadId, frame, "Pinned policy point scope",
                physical.FromMeters, physical.ToMeters, physical.OffsetFromMeters, physical.OffsetToMeters);
            if (requested.Compare(existing) != RepairScopeComparison.Disjoint)
                return row.State == "CONFIRMED" ? "completed_scope_conflict" : "field_point_active_scope_conflict";
        }
        return null;
    }
}
