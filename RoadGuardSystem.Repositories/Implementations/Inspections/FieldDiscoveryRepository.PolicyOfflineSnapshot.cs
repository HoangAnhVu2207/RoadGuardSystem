using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Offline;
namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository
{
    private async Task<object> ReadPolicyAuthorityInTransactionAsync(OfflinePointSnapshotQuery query, CancellationToken token)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Snapshot transaction required.");
        if (!PolicyPointsEnabled) throw new OfflineAdmissionRejectedException(404, "feature_disabled");
        if (!await HasAuthorityAsync(db, query.ActorId, UserRoleCode.RepairCrew, query.ProjectId, query.IssuedAt, token))
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        var (parent, assignment) = await CrewParentAsync(query.ActorId, query.ProjectId, query.TaskId, query.AssignmentId, token);
        if (!CanReport(parent.Status)) throw new OfflineAdmissionRejectedException(409, "point_parent_unavailable");
        if (!await db.Set<OfflineDeviceRegistration>().AnyAsync(x => x.Id == query.DeviceRegistrationId && x.ProjectId == query.ProjectId &&
            x.ActorId == query.ActorId && x.RoleSnapshot == UserRoleCode.RepairCrew &&
            !db.Set<OfflineDeviceRevocation>().Any(r => r.ProjectId == query.ProjectId && r.DeviceRegistrationId == x.Id), token))
            throw new OfflineAdmissionRejectedException(403, "access_forbidden");
        var intent = await db.Set<FieldPolicyTaskIntent>().AsNoTracking().SingleOrDefaultAsync(x => x.TaskId == parent.Id &&
            x.ProjectId == query.ProjectId, token);
        var mode = intent?.Mode ?? FieldPolicyPointRules.MeasureOnly; Guid? setId = intent?.PolicySetId;
        if (parent.TaskMode == "NORMAL" && intent is null)
        {
            var sets = await PolicySets.AsNoTracking().Where(x => x.ProjectId == query.ProjectId && x.PublishedAt <= query.IssuedAt &&
                x.EffectiveFrom <= query.IssuedAt && x.EffectiveTo > query.IssuedAt && x.RevokedAt == null).Select(x => x.Id).Take(2).ToArrayAsync(token);
            if (sets.Length > 1) throw new OfflineAdmissionRejectedException(409, "policy_application_ambiguous");
            if (sets.Length == 1) { mode = FieldPolicyPointRules.ConditionalRepair; setId = sets[0]; }
        }
        var policySet = setId is Guid id ? await PolicySets.AsNoTracking().SingleOrDefaultAsync(x => x.Id == id && x.ProjectId == query.ProjectId, token) : null;
        var policyIds = policySet?.Rules().Select(x => x.PolicyRevisionId).Distinct().ToArray() ?? [];
        if (policyIds.Length > 100) throw new OfflineAdmissionRejectedException(409, "point_snapshot_policy_limit_exceeded");
        var policies = await db.Set<RepairPolicyRevision>().AsNoTracking().Where(x => policyIds.Contains(x.Id) && x.ProjectId == query.ProjectId)
            .Include(x => x.Measurements).Include(x => x.Revocations).OrderBy(x => x.Id).ToArrayAsync(token);
        var rows = await PolicyPoints.AsNoTracking().Where(x => x.ProjectId == query.ProjectId && x.ParentTaskId == parent.Id &&
            x.AssignmentId == assignment.Id && x.CrewId == query.ActorId).OrderBy(x => x.Id).Take(1001).ToArrayAsync(token);
        if (rows.Length > 1000) throw new OfflineAdmissionRejectedException(409, "point_snapshot_point_limit_exceeded");
        FieldPointWindow? window = null; string? windowReason = null;
        if (setId is not null)
        {
            try
            {
                var prospective = FieldPolicyPointExecution.Record(Guid.NewGuid(), query.ProjectId, parent.Id, assignment.Id,
                    query.ActorId, FieldPolicyPointRules.AssignedDefect, parent.DefectId, null, mode, setId, query.IssuedAt);
                window = await PolicyWindowAsync(prospective, token);
            }
            catch (Denied denial) { windowReason = denial.Result.Code; }
        }
        var pointPins = new List<object>();
        foreach (var row in rows)
            pointPins.Add(new
            {
                row.Id,
                version = Version(row.RowVersion),
                row.State,
                subjectVersion = await PolicySubjectAsync(row, token),
                row.StartOriginId,
                row.FinishOriginId
            });
        return new
        {
            schemaVersion = 4,
            query.SnapshotId,
            query.ProjectId,
            query.TaskId,
            query.AssignmentId,
            query.ActorId,
            query.DeviceRegistrationId,
            query.IssuedAt,
            assignmentMode = mode,
            policySetRevisionId = setId,
            policySet = policySet is null ? null : SetView(policySet),
            policies = policies.Select(x => new
            {
                x.Id,
                x.DefectTypeCode,
                x.ChecklistVersion,
                x.PublishedAt,
                revoked = x.IsRevoked,
                measurements = x.Measurements.ToArray(),
                stopConditions = x.StopConditions.ToArray()
            }).ToArray(),
            parent.MeasurementScope,
            parent.RequiredMeasurementType,
            parentStartOriginId = window?.ParentStartOriginId,
            originalWindowStartedAt = window?.OriginalStartAt,
            windowExpiresAt = window?.ExpiresAt,
            reasonCode = windowReason,
            points = pointPins,
            executionTimeProvenance = "UNCERTAIN",
            executionPermission = "REQUIRES_PINNED_POLICY_AND_ORIGINAL_WINDOW"
        };
    }
}
