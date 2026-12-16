using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using NetTopologySuite.LinearReferencing;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<CrewTaskResponse> DispatchNormalPlanAsync(CrewTaskCommand command, NormalPlanDispatchInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        var project = command.ProjectId!.Value;
        var package = await LoadNormalPackageAsync(project, command.TaskId!.Value, ct);
        RequireCrewVersion(command, package.Tag);
        if (input.PlanRevisionId != package.CurrentRevisionId || package.State != "APPROVED")
            Deny(409, "plan_not_approved");
        if (input.CrewId == Guid.Empty || input.ExpectedRevisionId == Guid.Empty || input.EndsAt <= now)
            Deny(422, "validation_error");
        if (!await db.Projects.AnyAsync(p => p.Id == project && p.Status == ProjectStatus.Active, ct))
            Deny(422, "invalid_scope");

        var revision = await ReadNormalPlanRevisionAsync(package, ct);
        var items = await ReadNormalPlanItemsAsync(package, ct);
        if (revision.State != "APPROVED" || items.Length == 0 || items.Any(i => i.Decision != "PASS"))
            Deny(409, "plan_not_approved");
        var route = await CrewTaskRouteResolver.ReadAsync(db, project, package.RouteId, ct);
        if (route is null || !route.SourceCurrent || !string.Equals(route.GeometryVersion, revision.GeometryVersion, StringComparison.Ordinal))
            Deny(409, "geometry_version_mismatch");
        var defectIds = items.Select(item => item.DefectId).ToArray();
        var anchors = await ReadNormalPlanAnchorsAsync(project, route, defectIds, "result_not_ready", 409, ct);
        var currentSections = route.Sections.ToLookup(s => s.RoadSectionVersionId);
        if (items.Any(item => anchors[item.DefectId].RoadSectionVersionId != item.RoadSectionVersionId ||
            !currentSections.Contains(item.RoadSectionVersionId)))
            Deny(409, "geometry_version_mismatch");
        // Do not let the aggregate route expiry hide an expired selected section.
        if (route.WarrantyEndsAt <= now || items.Any(i => currentSections[i.RoadSectionVersionId].Any(s => s.WarrantyEndsAt <= now)))
            Deny(409, "warranty_not_active");

        var approvedScope = Decode<CrewTaskScope>(revision.ScopeSnapshot);
        var points = approvedScope.Defects.ToDictionary(defect => defect.DefectId);
        if (points.Count != defectIds.Length || anchors.Values.Any(anchor =>
            !points.TryGetValue(anchor.Id, out var approved) || approved.Code != anchor.DefectTypeCode ||
            anchor.Geometry is not Point location ||
            Wgs84DisplayProjection.Coordinates(location.Coordinate, location.SRID) is not { } position ||
            approved.Point.Latitude != position[1] || approved.Point.Longitude != position[0]))
            Deny(409, "geometry_version_mismatch");

        await RequireNormalDefectsAvailableAsync(project, defectIds, package.Id, ct);
        await RequireNormalObligationLinksAsync(package.Id,
            await ReadNormalPlanObligationsAsync(project, route, anchors, ct), ct);

        var task = new CrewTaskRow
        {
            Id = Guid.NewGuid(),
            ProjectId = project,
            RouteId = route.RouteId,
            Kind = "NORMAL",
            State = "DRAFT",
            EndsAt = input.EndsAt,
            CreatedAt = now,
            CreatedBy = command.ActorId,
            Version = 1,
            RouteSnapshot = JsonSerializer.Serialize(route, Json),
            WorkScope = revision.ScopeSnapshot,
            PackageId = package.Id,
            Round = 1
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTasks (Id,ProjectId,RouteId,Kind,State,EndsAt,CreatedAt,CreatedBy,RouteSnapshot,WorkScope,PackageId,Round)
            VALUES ({task.Id},{task.ProjectId},{task.RouteId},{task.Kind},{task.State},{task.EndsAt},{now},{command.ActorId},
                {task.RouteSnapshot},{task.WorkScope},{task.PackageId},{task.Round})
            """, ct);
        await OfferToCrewAsync(task, new CrewTaskAssignInput(input.CrewId, input.ExpectedRevisionId), now, ct);
        task.Version++;
        await SaveCrewTaskAsync(task, ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.NormalRepairRounds (TaskId,Round,DueAt) VALUES ({task.Id},{task.Round},{task.EndsAt})
            """, ct);
        foreach (var item in items)
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.NormalRepairRoundItems (TaskId,Round,DefectId,AttemptId,Kind)
                VALUES ({task.Id},{task.Round},{item.DefectId},{Guid.NewGuid()},'NORMAL')
                """, ct);
        await WriteCrewEventAsync(task, command, now, revision.GeometryVersion, ct);
        await UpdateNormalPackageAsync(package, package.CurrentRevisionId, "DISPATCHED", task.Id, ct);
        return new(201, Value: CrewTaskView(task, command.Role), Version: task.Tag, ResourceId: task.Id);
    }

    private async Task<Dictionary<Guid, Defect>> ReadNormalPlanAnchorsAsync(Guid project, CrewTaskRouteSnapshot route,
        Guid[] defects, string error, int status, CancellationToken ct)
    {
        var anchors = new Dictionary<Guid, Defect>();
        var sections = route.Sections.Select(s => s.RoadSectionVersionId).ToHashSet();
        var centerline = route.Centerline.Select(point => new CrewResultCoordinate(point[1], point[0])).ToArray();
        foreach (var id in defects.Order())
        {
            var defect = await db.Defects.FromSqlInterpolated($"""
                SELECT * FROM dbo.Defects WITH (UPDLOCK,HOLDLOCK) WHERE Id={id} AND ProjectId={project}
                """).AsNoTracking().SingleOrDefaultAsync(ct);
            if (defect?.RoadSectionVersionId is not Guid section || !sections.Contains(section) ||
                defect.Status != DefectStatus.Verified || defect.DefectTypeCode == "REPAIR_PATCH" ||
                defect.Geometry is not Point { IsEmpty: false } point ||
                Wgs84DisplayProjection.Coordinates(point.Coordinate, point.SRID) is not { } gps ||
                // Persisted defect geometry is a point, not a fresh phone capture with measured accuracy.
                !CrewResultRules.WithinPinnedRoute(new(gps[1], gps[0], 0), centerline))
                Deny(status, error);
            anchors.Add(id, defect);
        }
        return anchors;
    }

    private async Task RequireNormalDefectsAvailableAsync(Guid project, Guid[] defectIds, Guid? packageId, CancellationToken ct)
    {
        var claims = await NormalRepairDefectClaims.LockActiveOrClosed(db, project)
            .Where(row => defectIds.Contains(row.DefectId)).ToArrayAsync(ct);
        if (claims.Any(row => row.Closed || row.PackageId != packageId) ||
            packageId.HasValue && claims.Length != defectIds.Length)
            Deny(409, "result_not_ready");
        await RequireCrewResultSchemaAsync(ct);
        var acceptedFastTrack = db.Database.SqlQuery<Guid?>($"""
            SELECT DefectId AS [Value] FROM dbo.CrewTaskResults
            WHERE ProjectId={project} AND Kind='FAST_TRACK' AND State='ACCEPTED' AND DefectId IS NOT NULL
            """);
        if (await acceptedFastTrack.AnyAsync(id => id.HasValue && defectIds.Contains(id.Value), ct))
            Deny(409, "result_not_ready");
    }

    private async Task<RepairObligation[]> ReadNormalPlanObligationsAsync(Guid project, CrewTaskRouteSnapshot route,
        Dictionary<Guid, Defect> anchors, CancellationToken ct)
    {
        var defects = anchors.Keys.ToArray();
        var obligations = await db.RepairObligations.AsNoTracking().Include(row => row.Scope)
            .Where(row => defects.Contains(row.DefectId) && row.Kind == RepairObligationKind.FormalRepair &&
                row.EffectiveResolutionDecisionId == null).OrderBy(row => row.Id).ToArrayAsync(ct);
        // Same defect ID alone cannot prove that independent formal scopes were completed.
        if (obligations.GroupBy(row => row.DefectId).Any(group => group.Count() > 1)) Deny(409, "result_not_ready");
        foreach (var obligation in obligations)
        {
            if (obligation.ProjectId != project || obligation.CurrentRepairItemId.HasValue ||
                obligation.EffectiveResolutionHeadDecisionId.HasValue || obligation.SafetyResolutionId.HasValue ||
                await ObligationResponsibilityScope.ResolveAsync(db, obligation.Id, obligation.ProjectId, ct) != project ||
                !await ProvesNormalObligationScopeAsync(route, anchors[obligation.DefectId], obligation.Scope, ct))
                Deny(409, "result_not_ready");
        }
        return obligations;
    }

    private async Task<bool> ProvesNormalObligationScopeAsync(CrewTaskRouteSnapshot route, Defect anchor, RepairActualScope scope,
        CancellationToken ct)
    {
        var section = await db.RoadSectionVersions.AsNoTracking().SingleAsync(row => row.Id == anchor.RoadSectionVersionId, ct);
        if (scope.PhysicalRoadId != section.RoadSectionId ||
            !route.Sections.Any(s => s.SectionId == section.RoadSectionId && s.RoadSectionVersionId == section.Id) ||
            anchor.Geometry is not Point { IsEmpty: false } point || section.Geometry.IsEmpty ||
            point.SRID != section.Geometry.SRID || !SpatialConstants.IsAllowedProjectUtmSrid(point.SRID)) return false;
        var native = await db.Set<NativeRouteVersionFacts>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.RoadSectionVersionId == section.Id, ct);
        // A calibrated or segmented legacy frame cannot be established by a B5 point and road-section ID alone.
        if (native is not null && (native.SampleOnly || native.CalibrationJson is not null || native.JunctionOffsetMeters.HasValue)) return false;
        var frame = "h4-frame-v1:" + Hash(new
        {
            routeVersionId = section.Id,
            segmentSetId = (Guid?)null,
            layoutRevisionId = (Guid?)null,
            slabId = (string?)null,
            crsProfileRevisionId = native?.CrsProfileRevisionId
        });
        if (!string.Equals(scope.LocationVersion, frame, StringComparison.Ordinal)) return false;
        var indexed = new LengthIndexedLine(section.Geometry);
        var station = indexed.Project(point.Coordinate);
        var offset = indexed.ExtractPoint(station).Distance(point.Coordinate);
        // Require the point in the source bounds even when the offset orientation isn't part of the frozen frame.
        return station >= (double)scope.From && station <= (double)scope.To &&
            -offset >= (double)scope.OffsetFrom && offset <= (double)scope.OffsetTo;
    }

    private async Task RequireNormalObligationLinksAsync(Guid packageId, RepairObligation[] obligations, CancellationToken ct)
    {
        var links = await db.Database.SqlQuery<Guid>($"""
            SELECT ObligationId AS [Value] FROM dbo.NormalRepairObligationLinks WHERE PackageId={packageId}
            """).ToArrayAsync(ct);
        if (!links.ToHashSet().SetEquals(obligations.Select(o => o.Id))) Deny(409, "result_not_ready");
    }
}
