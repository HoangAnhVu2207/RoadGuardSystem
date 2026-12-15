using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed record ReservedNormalDefect(Guid RouteId, string RouteSnapshot);

    private async Task MaterializeNormalDefectAsync(Guid project, CrewReviewRow row, Guid actor, string? severity,
        string reason, DateTimeOffset now, CancellationToken ct)
    {
        if (row.DefectId is not Guid defectId || !await NormalRepairSchema.IsAvailableAsync(db, ct)) return;
        var reserved = await db.Database.SqlQuery<ReservedNormalDefect>($"""
            SELECT t.RouteId, t.RouteSnapshot
            FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks t ON t.Id=r.TaskId AND t.ProjectId=r.ProjectId AND t.AssignmentId=r.AssignmentId
            JOIN dbo.CrewTaskLocalDefects l ON l.TaskId=r.TaskId AND l.AssignmentId=r.AssignmentId
                AND l.LocalDefectId=r.LocalDefectId AND l.DefectId=r.DefectId
            WHERE r.Id={row.Id} AND r.ProjectId={project} AND r.DefectId={defectId}
            """).SingleOrDefaultAsync(ct);
        // Results for a previously known defect already carry that defect's identity and position.
        if (reserved is null) return;

        var route = Decode<CrewTaskRouteSnapshot>(reserved.RouteSnapshot);
        var existing = await db.Defects.FromSqlInterpolated($"""
            SELECT * FROM dbo.Defects WITH (UPDLOCK,HOLDLOCK) WHERE Id={defectId}
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        if (existing is not null)
        {
            if (existing.ProjectId != project || !route.Sections.Any(section => section.RoadSectionVersionId == existing.RoadSectionVersionId) ||
                existing.Status != DefectStatus.Verified)
                Deny(409, "result_not_ready");
            return;
        }
        if (!Enum.TryParse<DefectSeverity>(severity, ignoreCase: true, out var confirmedSeverity) ||
            confirmedSeverity == DefectSeverity.Unknown) Deny(422, "validation_error");

        var result = Decode<CrewReviewEvidence>(row.ResultJson);
        var code = result.Code;
        var point = result.Point;
        if (code is null || code == "REPAIR_PATCH" || !FixedDefectCatalog.Contains(code) || point is null ||
            !await db.DefectTypes.AnyAsync(type => type.Code == code && type.IsActive, ct)) Deny(409, "result_not_ready");
        var evidence = (await NormalFastTrackSources.ReadAsync(db, project, reserved.RouteId, [defectId], ct))
            .Where(source => source.ResultId == row.Id).ToArray();
        if (!evidence.Any(source => source.Purpose == "BEFORE" && source.Latitude == point.Latitude &&
                source.Longitude == point.Longitude && source.AccuracyMeters == point.AccuracyMeters && source.CapturedAt == point.CapturedAt))
            Deny(409, "result_not_ready");
        var centerline = route.Centerline.Select(position => new CrewResultCoordinate(position[1], position[0])).ToArray();
        if (!CrewResultRules.WithinPinnedRoute(new(point.Latitude, point.Longitude, point.AccuracyMeters), centerline))
            Deny(409, "result_not_ready");
        var chainage = CrewRouteChainage(route, new(point.Latitude, point.Longitude, point.AccuracyMeters));
        var pinned = route.Sections.Where(section => section.FromM <= chainage && chainage <= section.ToM)
            .OrderBy(section => section.WarrantyEndsAt).ThenBy(section => section.FromM).FirstOrDefault();
        if (pinned is null) Deny(409, "result_not_ready");
        var section = await db.RoadSectionVersions.AsNoTracking()
            .SingleOrDefaultAsync(version => version.Id == pinned.RoadSectionVersionId && version.RoadSectionId == pinned.SectionId, ct);
        if (section is null) Deny(409, "result_not_ready");
        var srid = section.Geometry.SRID;
        var coordinate = Wgs84MetricProjection.Project(point.Longitude, point.Latitude, srid);
        if (coordinate is null) Deny(409, "result_not_ready");

        db.Defects.Add(Defect.CreateFromFieldObservation(defectId, project, section.Id, code, confirmedSeverity,
            new Point(coordinate) { SRID = srid }, now, DefectStatus.Verified));
        var proof = JsonSerializer.Serialize(new { ResultId = row.Id, result.EvidenceRefs }, Json);
        db.DefectVerificationLogs.Add(DefectVerificationLog.Create(Guid.NewGuid(), defectId, null,
            DefectVerificationAction.Confirm, null, proof, null, null, actor, reason[..Math.Min(reason.Length, 1000)]));
        await db.SaveChangesAsync(ct);
    }
}
