using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

public sealed partial class RepairWorkflowRepository
{
    internal static Task<int> LockDiscoveryRoadAsync(RoadGuardDbContext db, Guid projectId, Guid physicalRoadId,
        CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller-owned repair transaction required.");
        var resource = $"RoadGuard.FieldDiscovery:{projectId:D}:{physicalRoadId:D}";
        return db.Database.ExecuteSqlInterpolatedAsync(
            $"DECLARE @result int; EXEC @result=sys.sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; IF @result < 0 THROW 51991, 'Field discovery road lock unavailable.', 1;", token);
    }

    internal static async Task<bool> HasDiscoveryScopeConflictAsync(RoadGuardDbContext db, Guid projectId, RepairActualScope scope,
        RepairActualScopeData physical, Guid? excludeObligationId, CancellationToken token, Guid? excludePointId = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller-owned repair transaction required.");
        var candidates = await db.Set<RepairObligation>().AsNoTracking()
            .Where(row => row.ProjectId == projectId && (excludeObligationId == null || row.Id != excludeObligationId) &&
                row.Scope.PhysicalRoadId == physical.PhysicalRoadId &&
                row.EffectiveResolutionDecisionId == null && row.SafetyResolutionId == null)
            .Select(row => row.Scope).ToArrayAsync(token);
        return candidates.Any(other => scope.Compare(other) != RepairScopeComparison.Disjoint) ||
            await PointScopeConflictAsync(db, projectId, scope, null, excludePointId, token) is not null;
    }

    internal static byte? DiscoveryMeasurementType(RepairPolicyRevision policy)
    {
        var type = policy.Measurements.OrderBy(row => row.Code, StringComparer.Ordinal)
            .Select(row => Enum.TryParse<MeasurementType>(row.Code, out var parsed) && parsed.ToString() == row.Code
                ? parsed : MeasurementType.Unknown)
            .FirstOrDefault(row => row is >= MeasurementType.DepressionDepth and <= MeasurementType.DepressionWidth);
        return type == MeasurementType.Unknown ? null : (byte)type;
    }

    internal async Task<FieldDiscoveryRepairView> CreateDiscoveryRepairAsync(FieldDiscovery observation,
        FieldDiscoveryGrant grant, Defect defect, RepairActualScope scope, RepairActualScopeData physical,
        RepairPolicyRevision policy, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Caller-owned repair transaction required.");
        if (observation.State != "FAST_TRACK_READY" || observation.DefectId != defect.Id || observation.GrantId != grant.Id ||
            observation.ProjectId != grant.ProjectId || observation.ParentTaskId != grant.ParentTaskId ||
            observation.ParentAssignmentId != grant.ParentAssignmentId || observation.CrewId != grant.CrewId ||
            defect.ProjectId != grant.ProjectId || physical.RouteVersionId != defect.RoadSectionVersionId ||
            policy.Id != grant.PolicyRevisionId || policy.ProjectId != grant.ProjectId || policy.DefectTypeCode != defect.DefectTypeCode ||
            DiscoveryMeasurementType(policy) is not byte requiredMeasurement)
            throw new ArgumentException("The field observation requires an admitted scope and policy.");

        var parent = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == observation.ParentTaskId, token);
        var native = await db.Set<NativeRouteVersionFacts>().AsNoTracking()
            .SingleOrDefaultAsync(row => row.RoadSectionVersionId == physical.RouteVersionId, token);
        Guid? map = parent.RoadSectionVersionId == physical.RouteVersionId && parent.SegmentSetId == physical.SegmentSetId &&
            parent.LayoutRevisionId == physical.LayoutRevisionId && parent.CrsProfileRevisionId == native?.CrsProfileRevisionId
            ? parent.MapPublicationId : null;
        var input = new RepairFieldTaskData(defect.Id, VersionOf(defect), null, FieldDiscovery.SourceKind,
            physical.RouteVersionId, physical.SegmentSetId, physical.LayoutRevisionId, physical.SlabId, "POST_REPAIR",
            requiredMeasurement, JsonSerializer.Serialize(new { observationId = observation.Id, grant.SegmentId }, Json),
            null, observation.CrewId, grant.EndsAt, map, native?.CrsProfileRevisionId, observation.Id);
        var source = await FieldCore().ValidateRepairTaskSourcesInTransactionAsync(observation.ProjectId, input, defect, token);
        if (source.Code is not null) throw new RepairFieldCoreRejectedException(source.Status, source.Code);

        var now = clock.GetUtcNow();
        var reason = $"Field observation {observation.Id:D} admitted by grant {grant.Id:D}.";
        var obligation = RepairObligation.Create(Guid.NewGuid(), observation.ProjectId, defect.Id,
            RepairObligationKind.FormalRepair, true, scope);
        var package = RepairPackage.Create(Guid.NewGuid(), observation.ProjectId, defect.Id, [obligation]);
        db.Add(package);
        db.Entry(package).Property(row => row.DefectStatusAtAnchor).CurrentValue = defect.Status;
        AuditProducer(observation.CrewId, "repair_package_created", "RepairPackage", package.Id, reason,
            new { observationId = observation.Id, grantId = grant.Id, grant.GrantedBy, defectId = defect.Id, obligationId = obligation.Id });
        await db.SaveChangesAsync(token);

        var packageVersion = VersionOf(package);
        var item = RepairItem.ProposeWithPlan(Guid.NewGuid(), obligation, RepairMode.FastTrack,
            grant.GrantedBy, UserRoleCode.ProjectManager, now, new(grant.RepairPlan, policy.ChecklistVersion));
        package.AddItem(item);
        Touch(package);
        await db.SaveChangesAsync(token);
        db.Entry(obligation).Property(row => row.CurrentRepairItemId).CurrentValue = item.Id;
        Lifecycle(item, grant.GrantedBy, UserRoleCode.ProjectManager, "PROPOSED", reason, packageVersion, now);
        AuditProducer(observation.CrewId, "repair_item_proposed", "RepairItem", item.Id, reason,
            new { observationId = observation.Id, grantId = grant.Id, grant.GrantedBy, item.ProposalPlanHash, item.ChecklistVersion });
        await db.SaveChangesAsync(token);

        var (binding, task, version) = await BindAssignedRepairAsync(package, obligation, item, defect, input, policy,
            grant.GrantedBy, reason, VersionOf(item), now, token, observation.CrewId);
        return new(package.Id, item.Id, task.Id, binding.AssignmentId, version);
    }

    internal static Task<bool> IsDelegatedDiscoveryTaskAsync(RoadGuardDbContext context, Guid projectId, Guid taskId,
        CancellationToken token)
        => (from task in context.FieldInspectionTasks.AsNoTracking()
            join observation in context.Set<FieldDiscovery>().AsNoTracking()
                on task.FieldDiscoveryId equals (Guid?)observation.Id
            where task.Id == taskId && task.ProjectId == projectId && observation.ProjectId == projectId &&
                task.RepairItemId != null && task.RepairItemId == observation.RepairItemId
            select task.Id).AnyAsync(token);

    private sealed record DiscoveryExecutionAdmission(Guid ObservationId, Guid GrantId, DateTimeOffset ExpiresAt);

    private async Task<DiscoveryExecutionAdmission?> GuardDiscoveryExecutionStartAsync(RepairItem item, RepairObligation obligation,
        RepairFieldTaskBinding binding, RepairMeasurementAssessment assessment, CancellationToken token)
    {
        var child = await db.FieldInspectionTasks.AsNoTracking().SingleAsync(row => row.Id == binding.TaskId, token);
        if (child.FieldDiscoveryId is not Guid observationId) return null;
        var observation = await db.Set<FieldDiscovery>().AsNoTracking().SingleAsync(row => row.Id == observationId &&
            row.ProjectId == item.ProjectId && row.DefectId == item.DefectId, token);
        if (observation.RepairItemId != item.Id) return null;
        if (offlineRepairContext is not null) Deny(409, "field_observation_online_start_required");

        var grant = await db.Set<FieldDiscoveryGrant>().FromSqlInterpolated(
            $"SELECT * FROM [FieldDiscoveryGrants] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={observation.GrantId}")
            .AsNoTracking().SingleOrDefaultAsync(token);
        var now = clock.GetUtcNow();
        if (observation.State != "FAST_TRACK_READY" || grant is null || grant.ProjectId != item.ProjectId ||
            grant.ParentTaskId != observation.ParentTaskId || grant.ParentAssignmentId != observation.ParentAssignmentId ||
            grant.CrewId != binding.CrewId || observation.CrewId != binding.CrewId ||
            grant.PolicyRevisionId != binding.PolicyRevisionId || grant.RevokedAt is not null || now < grant.StartsAt || now >= grant.EndsAt)
            Deny(409, "field_observation_grant_not_active");

        var currentParent = await (from task in db.FieldInspectionTasks.AsNoTracking()
                                   join assignment in db.FieldInspectionAssignments.AsNoTracking() on task.Id equals assignment.FieldInspectionTaskId
                                   where task.Id == grant.ParentTaskId && task.ProjectId == item.ProjectId &&
                                       (task.Status == FieldInspectionTaskStatus.InProgress || task.Status == FieldInspectionTaskStatus.SupplementRequired) &&
                                       now < task.DueAt && assignment.Id == grant.ParentAssignmentId && assignment.AssignedToUserId == grant.CrewId &&
                                       assignment.Status == FieldInspectionAssignmentStatus.Active && assignment.EndedAt == null
                                   select new { task.DueAt }).SingleOrDefaultAsync(token);
        if (currentParent is null) Deny(409, "field_observation_parent_assignment_changed");

        var granted = JsonSerializer.Deserialize<RepairActualScopeData>(grant.ScopeJson, Json)!;
        if (granted.RouteVersionId != child.RoadSectionVersionId || granted.PhysicalRoadId != obligation.Scope.PhysicalRoadId ||
            granted.SegmentSetId != child.SegmentSetId || granted.LayoutRevisionId != child.LayoutRevisionId ||
            granted.SlabId is not null || child.SlabId is not null ||
            obligation.Scope.From < granted.FromMeters || obligation.Scope.To > granted.ToMeters ||
            obligation.Scope.OffsetFrom < granted.OffsetFromMeters || obligation.Scope.OffsetTo > granted.OffsetToMeters)
            Deny(409, "field_observation_location_changed");

        var proof = JsonSerializer.Deserialize<RepairFieldPositionData>(assessment.LocationFactsJson, Json);
        if (proof is not
            {
                Kind: "POSITION_CHECKLIST", Checklist: "SEGMENT_MARKINGS_CONFIRMED",
                ObservedSlabId: null, Latitude: null, Longitude: null, ObservedChainageMeters: double chainage
            } || proof.ObservedRouteVersionId != child.RoadSectionVersionId || proof.ObservedSegmentId != grant.SegmentId ||
            !double.IsFinite(chainage) || chainage < (double)obligation.Scope.From || chainage > (double)obligation.Scope.To)
            Deny(409, "field_observation_location_changed");

        await LockDiscoveryRoadAsync(db, item.ProjectId, granted.PhysicalRoadId, token);
        var route = await (from version in db.RoadSectionVersions.AsNoTracking()
                           join road in db.RoadSections.AsNoTracking() on version.RoadSectionId equals road.Id
                           where version.Id == granted.RouteVersionId && version.IsCurrent &&
                               road.ProjectId == item.ProjectId && road.Id == granted.PhysicalRoadId
                           select version.Id).AnyAsync(token);
        var segment = await db.RoadSegments.AsNoTracking().SingleOrDefaultAsync(row => row.Id == grant.SegmentId &&
            row.SegmentSetId == child.SegmentSetId && row.RoadSectionVersionId == child.RoadSectionVersionId, token);
        if (!route || segment?.FromOffsetMeters is not double from || segment.ToOffsetMeters is not double to ||
            (double)obligation.Scope.From < from || (double)obligation.Scope.To > to)
            Deny(409, "field_observation_location_changed");
        if (await HasDiscoveryScopeConflictAsync(db, item.ProjectId, obligation.Scope, granted, obligation.Id, token))
            Deny(409, "field_observation_scope_conflict");
        return new(observation.Id, grant.Id, grant.EndsAt < currentParent.DueAt ? grant.EndsAt : currentParent.DueAt);
    }
}
