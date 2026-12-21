using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    // Uses the same project/physical-road transaction lock as native formal scopes and discovery START.
    // A point's immutable started assessment is a real reservation; no fake native task/item/decision is created.
    internal static async Task<string?> PointScopeConflictAsync(RoadGuardDbContext context, Guid project, RepairActualScope requested,
        Guid? defectId, Guid? excludePointId, CancellationToken token)
    {
        if (context.Database.CurrentTransaction is null) throw new InvalidOperationException("Point scope comparison requires the caller-owned transaction.");
        var started = from point in context.Set<FieldRepairPoint>().AsNoTracking()
                      join entry in context.Set<FieldRepairPointEntry>().AsNoTracking() on point.LatestAssessmentId equals (Guid?)entry.Id
                      join parent in context.FieldInspectionTasks.AsNoTracking() on point.ParentTaskId equals parent.Id
                      where point.ProjectId == project && parent.ProjectId == project && entry.ProjectId == project &&
                          entry.PointId == point.Id && entry.Kind == "ASSESSMENT" && point.StartOriginId != null &&
                          point.State != "NORMAL_REQUIRED" && point.State != "SOURCE_REJECTED" &&
                          (excludePointId == null || point.Id != excludePointId) &&
                          (point.State != "CONFIRMED" || defectId != null && point.ConfirmedDefectId == defectId)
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
        var policyStarted = from point in context.Set<FieldPolicyPointExecution>().AsNoTracking()
                            join entry in context.Set<FieldPolicyPointEntry>().AsNoTracking() on point.LatestAssessmentId equals (Guid?)entry.Id
                            join parent in context.FieldInspectionTasks.AsNoTracking() on point.ParentTaskId equals parent.Id
                            where point.ProjectId == project && entry.ProjectId == project && entry.PointId == point.Id &&
                                entry.Kind == "ASSESSMENT" && point.StartOriginId != null &&
                                point.State != "NORMAL_REQUIRED" && point.State != "SOURCE_REJECTED" &&
                                (excludePointId == null || point.Id != excludePointId) &&
                                (point.State != "CONFIRMED" || defectId != null && point.DefectId == defectId)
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
