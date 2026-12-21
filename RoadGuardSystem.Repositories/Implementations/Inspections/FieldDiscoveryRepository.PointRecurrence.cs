using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    // A history reference for newly verified damage, never a native RepairDecision FK or renewed FT authority.
    private async Task ValidatePreviousPointConfirmationAsync(FieldDiscovery source, Guid confirmation, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Source lineage requires the caller transaction.");
        if (!await Points.AnyAsync(x => x.Id == source.Id && x.ProjectId == source.ProjectId, token))
            Deny(409, "point_recurrence_source_required");
        var prior = await (from entry in db.Set<FieldRepairPointEntry>().AsNoTracking()
                           join point in Points.AsNoTracking() on entry.PointId equals point.Id
                           join receipt in db.Set<FieldRepairPointReceipt>().AsNoTracking() on entry.Id equals receipt.EntryId
                           join oldSource in Observations.AsNoTracking() on point.Id equals oldSource.Id
                           where entry.Id == confirmation && entry.Kind == "CONFIRMED" && entry.ProjectId == source.ProjectId &&
                               point.ProjectId == source.ProjectId && point.Id != source.Id && point.State == "CONFIRMED" &&
                               point.ConfirmedAt == entry.RecordedAt && point.ConfirmedDefectId != null &&
                               oldSource.ProjectId == source.ProjectId && oldSource.DefectId == point.ConfirmedDefectId &&
                               (oldSource.State == "KEEP_NEW" || oldSource.State == "LINK_EXISTING")
                           select new { Point = point, entry.Id, receipt.OutcomeJson }).SingleOrDefaultAsync(token);
        if (prior is null) Deny(409, "point_recurrence_confirmation_unavailable");
        var outcome = JsonSerializer.Deserialize<Mutation>(prior.OutcomeJson, Json);
        var effect = outcome?.Value.Deserialize<FieldPointActionView>(Json);
        if (outcome?.Id != confirmation || outcome.Status != 201 || effect?.EntryId != confirmation ||
            effect.Point.Id != prior.Point.Id || effect.Point.State != "CONFIRMED" ||
            effect.Point.DefectId != prior.Point.ConfirmedDefectId)
            Deny(409, "point_recurrence_confirmation_unavailable");
        var submission = await Entries.AsNoTracking().SingleAsync(x => x.Id == source.LatestSubmissionId &&
            x.ObservationId == source.Id && x.ProjectId == source.ProjectId && x.Kind == "SUBMISSION", token);
        var current = JsonSerializer.Deserialize<FieldDiscoverySubmitInput>(submission.PayloadJson, Json)!;
        var parent = await ParentAsync(db, source.ProjectId, source.ParentTaskId, token);
        var old = await PointAssessmentAsync(prior.Point, token);
        var scope = current.Scope; var previous = old.Input.Source.Scope;
        if (source.CreatedAt <= prior.Point.ConfirmedAt || current.ObservedAt <= prior.Point.ConfirmedAt ||
            current.DefectTypeCode != old.Input.Source.DefectTypeCode || scope is null || previous is null ||
            parent is null || parent.RoadSectionVersionId != scope.RouteVersionId || parent.SegmentSetId != scope.SegmentSetId ||
            scope.FromMeters < 0 || scope.FromMeters >= scope.ToMeters || scope.OffsetFromMeters >= scope.OffsetToMeters ||
            scope.PhysicalRoadId != previous.PhysicalRoadId || scope.RouteVersionId != previous.RouteVersionId ||
            scope.SegmentSetId != previous.SegmentSetId || scope.LayoutRevisionId != previous.LayoutRevisionId || scope.SlabId != previous.SlabId ||
            scope.FromMeters >= previous.ToMeters || scope.ToMeters <= previous.FromMeters ||
            scope.OffsetFromMeters >= previous.OffsetToMeters || scope.OffsetToMeters <= previous.OffsetFromMeters)
            Deny(409, "point_recurrence_source_mismatch");
    }
}
