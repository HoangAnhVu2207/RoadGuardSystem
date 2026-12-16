using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

internal static class CrewMeasurementScopeReader
{
    public static CrewTaskPoint? Point(Defect defect) =>
        defect.Geometry is Point { IsEmpty: false } point &&
        Wgs84DisplayProjection.Coordinates(point.Coordinate, point.SRID) is { } position
            ? new(position[1], position[0], null)
            : null;

    public static string? BlockReason(Defect defect, CrewTaskRouteSnapshot route, DateTimeOffset now,
        IReadOnlySet<string> activeCodes, IReadOnlySet<Guid> pendingReview)
    {
        var section = route.Sections.FirstOrDefault(s => s.RoadSectionVersionId == defect.RoadSectionVersionId);
        return CrewMeasurementEligibility.BlockReason(defect.Status, section is not null && route.SourceCurrent,
            (section is not null && section.WarrantyEndsAt <= now) || route.WarrantyEndsAt <= now,
            defect.DefectTypeCode, activeCodes.Contains(defect.DefectTypeCode), Point(defect) is not null,
            pendingReview.Contains(defect.Id));
    }

    public static async Task<HashSet<string>> ActiveCodesAsync(RoadGuardDbContext db, CancellationToken ct)
    {
        var codes = FixedDefectCatalog.Codes.ToArray();
        return (await db.DefectTypes.AsNoTracking().Where(t => t.IsActive && codes.Contains(t.Code))
            .Select(t => t.Code).ToArrayAsync(ct)).ToHashSet(StringComparer.Ordinal);
    }

    public static async Task<HashSet<Guid>> PendingReviewAsync(RoadGuardDbContext db, Guid project, Guid[] ids,
        CancellationToken ct)
    {
        if (ids.Length == 0 || !await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(ct)) return [];

        var requested = JsonSerializer.Serialize(ids);
        var pending = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT r.DefectId AS [Value] FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId AND t.AssignmentId=r.AssignmentId AND t.Round=r.Round
            JOIN OPENJSON({requested}) WITH (Id uniqueidentifier '$') selected ON selected.Id=r.DefectId
            WHERE r.ProjectId={project} AND r.Kind IN ('OBSERVATION','FAST_TRACK') AND r.State='PENDING_PM'
            """).ToArrayAsync(ct);
        return pending.ToHashSet();
    }
}
