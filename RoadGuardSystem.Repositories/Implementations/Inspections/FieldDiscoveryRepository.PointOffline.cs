using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Offline;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository : IOfflinePointCommandAdapter
{
    public async Task<object> ReadAuthorityInTransactionAsync(OfflinePointSnapshotQuery query, CancellationToken token)
    {
        if (query.ProtocolVersion == 4) return await ReadPolicyAuthorityInTransactionAsync(query, token);
        if (query.ProtocolVersion != 3) throw new ArgumentException("Unsupported point snapshot version.");
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Point authority requires the snapshot transaction.");
        if (query.SnapshotId == Guid.Empty || !await HasAuthorityAsync(db, query.ActorId, UserRoleCode.RepairCrew,
            query.ProjectId, query.IssuedAt, token)) throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        var (parent, assignment) = await CrewParentAsync(query.ActorId, query.ProjectId, query.TaskId, query.AssignmentId, token);
        if (!CanReport(parent.Status)) throw new OfflineAdmissionRejectedException(409, "point_parent_unavailable");
        var device = await db.Set<OfflineDeviceRegistration>().AsNoTracking().SingleOrDefaultAsync(x =>
            x.Id == query.DeviceRegistrationId && x.ProjectId == query.ProjectId && x.ActorId == query.ActorId &&
            x.RoleSnapshot == UserRoleCode.RepairCrew, token);
        if (device is null || await db.Set<OfflineDeviceRevocation>().AnyAsync(x => x.ProjectId == query.ProjectId &&
            x.DeviceRegistrationId == query.DeviceRegistrationId, token)) throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        var grants = await (from grant in Grants.AsNoTracking()
                            join capability in db.Set<FieldPointGrantCapability>().AsNoTracking() on grant.Id equals capability.GrantId
                            where grant.ProjectId == query.ProjectId && capability.ProjectId == query.ProjectId &&
                                grant.ParentTaskId == parent.Id && capability.TaskId == parent.Id &&
                                grant.ParentAssignmentId == assignment.Id && capability.AssignmentId == assignment.Id &&
                                grant.CrewId == query.ActorId && capability.CrewId == query.ActorId &&
                                grant.CreatedAt <= query.IssuedAt && capability.IssuedAt <= query.IssuedAt && grant.RevokedAt == null &&
                                grant.EndsAt > query.IssuedAt
                            orderby grant.Id
                            select grant).Take(101).ToArrayAsync(token);
        if (grants.Length > 100) throw new OfflineAdmissionRejectedException(409, "point_snapshot_grant_limit_exceeded");
        var pins = new List<object>();
        foreach (var grant in grants)
        {
            var policy = await PolicyAsync(query.ProjectId, grant.PolicyRevisionId, token);
            if (policy is null || policy.IsRevoked || policy.PublishedAt > query.IssuedAt) continue;
            var window = await FieldPointWindowResolver.ResolveParentAsync(db, query.ProjectId, parent.Id, assignment.Id,
                query.ActorId, grant, token);
            pins.Add(new
            {
                grant = GrantView(grant, policy),
                parentStartOriginId = window.Window?.ParentStartOriginId,
                originalWindowStartedAt = window.Window?.OriginalStartAt,
                windowExpiresAt = window.Window?.ExpiresAt,
                reasonCode = window.MissingReason
            });
        }
        var pointRows = await (from point in Points.AsNoTracking()
                               join source in Observations.AsNoTracking() on point.Id equals source.Id
                               where point.ProjectId == query.ProjectId && point.ParentTaskId == parent.Id &&
                                   point.ParentAssignmentId == assignment.Id && point.CrewId == query.ActorId
                               orderby point.Id
                               select new { Point = point, SourceVersion = source.RowVersion }).Take(1001).ToArrayAsync(token);
        if (pointRows.Length > 1000) throw new OfflineAdmissionRejectedException(409, "point_snapshot_point_limit_exceeded");
        var pointPins = pointRows.Select(x => new
        {
            x.Point.Id,
            version = Version(x.Point.RowVersion),
            x.Point.State,
            sourceVersion = Version(x.SourceVersion),
            x.Point.ParentStartOriginId,
            x.Point.OriginalWindowExpiresAt
        }).ToArray();
        return new
        {
            schemaVersion = OfflineFieldPointProtocol.Version,
            query.SnapshotId,
            query.ProjectId,
            query.TaskId,
            query.AssignmentId,
            query.ActorId,
            query.DeviceRegistrationId,
            query.IssuedAt,
            grants = pins,
            points = pointPins,
            executionTimeProvenance = "UNCERTAIN",
            executionPermission = "REQUIRES_PINNED_GRANT_AND_ORIGINAL_WINDOW"
        };
    }
}
