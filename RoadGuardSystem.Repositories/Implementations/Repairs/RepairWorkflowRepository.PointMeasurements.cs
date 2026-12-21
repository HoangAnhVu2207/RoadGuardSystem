using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Inspections;
using System.Text.Json;
namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    private static bool PointMeasurementCovers(AcceptedPointMeasurement source, RepairActualScope target)
    {
        var scope = source.Assessment.Facts.Scope;
        var frame = "h4-frame-v1:" + SourceHash(new
        {
            routeVersionId = scope.RouteVersionId,
            scope.SegmentSetId,
            scope.LayoutRevisionId,
            scope.SlabId,
            crsProfileRevisionId = source.CrsProfileRevisionId
        });
        return scope.PhysicalRoadId == target.PhysicalRoadId && frame == target.LocationVersion &&
            scope.FromMeters <= target.From && scope.ToMeters >= target.To &&
            scope.OffsetFromMeters <= target.OffsetFrom && scope.OffsetToMeters >= target.OffsetTo;
    }
    private async Task RecheckPointPlanSourceAsync(RepairItem item, RepairObligation obligation, CancellationToken token)
    {
        var pin = await db.Set<FieldPolicyNormalPlanSource>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ItemId == item.Id && x.ProjectId == item.ProjectId, token);
        if (pin is null) return;
        var source = await AcceptedPointMeasurementSource.ReadAsync(db, item.ProjectId, item.DefectId,
            new("POINT_MEASUREMENT", pin.MeasuredSourceId, pin.MeasuredSourceVersion, pin.ContentHash), token);
        if (item.Mode != RepairMode.Normal || source is null || !PointMeasurementCovers(source, obligation.Scope))
            Deny(409, "accepted_measurement_source_required");
    }
    private async Task AuthorizePointPlanReuseAsync(RepairItem item, FieldInspectionTask task, Guid actor, CancellationToken token)
    {
        var pin = await db.Set<FieldPolicyNormalPlanSource>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.ItemId == item.Id && x.ProjectId == item.ProjectId, token);
        if (pin is null) return;
        var accepted = await AcceptedPointMeasurementSource.ReadAsync(db, item.ProjectId, item.DefectId,
            new("POINT_MEASUREMENT", pin.MeasuredSourceId, pin.MeasuredSourceVersion, pin.ContentHash), token);
        if (accepted is null) Deny(409, "accepted_measurement_source_required");
        foreach (var photo in accepted.Assessment.Photos)
        {
            var file = await db.Files.AsNoTracking().SingleAsync(x => x.Id == photo.FileId, token);
            var source = new
            {
                measuredSourceId = accepted.Referral.Id,
                measuredSourceVersion = pin.MeasuredSourceVersion,
                accepted.Referral.ContentHash,
                accepted.Referral.PointId,
                photo.Purpose,
                photo.CaptureOriginId,
                photo.CapturedAt,
                photo.CaptureFacts
            };
            db.Add(FieldInspectionEvidenceReuseDecision.Create(Guid.NewGuid(), item.ProjectId, task.Id, photo.FileId,
                pin.MeasuredSourceId, actor, "POINT_MEASUREMENT", photo.ChecksumSha256,
                JsonSerializer.Serialize(new
                {
                    source,
                    fileVersion = photo.FileVersion,
                    file.UploadedAt,
                    purpose = photo.Purpose,
                    checksum = photo.ChecksumSha256
                }, Json),
                "PM assigns native NORMAL plan pinned to this accepted measured dossier", clock.GetUtcNow()));
        }
        await db.SaveChangesAsync(token);
    }
}
