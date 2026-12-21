using System.Data;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Idempotency;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldDiscoveryRepository : IFieldRepairPointRepository
{
    private DbSet<FieldRepairPoint> Points => db.Set<FieldRepairPoint>();
    private static readonly string[] PointStates = ["RECORDED", "ASSESSED", "IN_PROGRESS", "FINISHED", "PENDING_REVIEW", "SUPPLEMENT_REQUIRED", "CONFIRMED", "INCIDENT_REVIEW", "NORMAL_REQUIRED", "SOURCE_REJECTED"];

    public Task<RepairWorkflowResult> RecordPointAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldRepairPointCreateInput input, string key, string parentVersion, CancellationToken token)
        => WriteAsync(actor, role, UserRoleCode.RepairCrew, project, "point.record", key,
            new { task, input, parentVersion },
            async ct => { await CrewParentAsync(actor, project, task, input.AssignmentId, ct); },
            ct => RecordPointCoreAsync(actor, project, task, input, parentVersion, ct), token);

    private async Task<Mutation> RecordPointCoreAsync(Guid actor, Guid project, Guid task,
        FieldRepairPointCreateInput input, string parentVersion, CancellationToken ct, PointTransport? transport = null)
    {
        if (db.Database.CurrentTransaction is null) throw new InvalidOperationException("Point writes require the caller transaction.");
        if (transport is null) await GuardPointOnlineOriginAsync(project, input.ClientObservationId, ct);
        if (input.ClientObservationId == Guid.Empty || input.AssignmentId == Guid.Empty) Deny(400, "validation_error");
        if (await PolicyPoints.AnyAsync(x => x.Id == input.ClientObservationId, ct))
            Deny(409, "point_identity_conflict");
        var (parent, assignment) = await CrewParentAsync(actor, project, task, input.AssignmentId, ct);
        RequireVersion(parentVersion, parent.RowVersion);
        if (!CanReport(parent.Status)) Deny(409, "invalid_state_transition");
        var observation = await Observations.FromSqlInterpolated(
            $"SELECT * FROM [FieldDiscoveries] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={input.ClientObservationId}")
            .SingleOrDefaultAsync(ct);
        if (observation is not null && (observation.ProjectId != project || observation.ParentTaskId != task ||
            observation.ParentAssignmentId != assignment.Id || observation.CrewId != actor ||
            observation.ClientObservationId != input.ClientObservationId)) Deny(409, "origin_content_conflict");
        var point = await Points.SingleOrDefaultAsync(row => row.Id == input.ClientObservationId, ct);
        if (point is not null)
        {
            if (transport?.RecordPointVersion is { } pinned) RequireVersion(pinned, point.RowVersion);
            else if (transport is not null && (point.State != "RECORDED" || observation!.State != "DRAFT"))
                Deny(409, "point_snapshot_version_required");
            var existing = await PointViewAsync(point, observation!, ct);
            return Outcome(point.Id, 201, existing.Version, existing) with { Replayed = true };
        }
        if (observation is not null || await Observations.AnyAsync(row => row.ProjectId == project &&
            row.CrewId == actor && row.ClientObservationId == input.ClientObservationId, ct))
            Deny(409, "field_point_legacy_identity_conflict");
        var now = clock.GetUtcNow();
        observation = new FieldDiscovery(input.ClientObservationId, project, task, assignment.Id, actor,
            input.ClientObservationId, now);
        Observations.Add(observation); await db.SaveChangesAsync(ct);
        point = FieldRepairPoint.Record(observation.Id, project, task, assignment.Id, actor, now);
        Points.Add(point);
        Audit(transport?.CallerId ?? actor, now, "field_point_recorded", "FieldRepairPoint", point.Id, "Record a point under its existing assignment",
            new { point.Id, point.ProjectId, point.ParentTaskId, point.ParentAssignmentId, point.CrewId, point.RuleVersion });
        await db.SaveChangesAsync(ct);
        var view = await PointViewAsync(point, observation, ct);
        return Outcome(point.Id, 201, view.Version, view);
    }

    public async Task<RepairWorkflowResult> ReadPointAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTaskId, string? state, int limit, Guid? afterId, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token)
    {
        if (role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor or UserRoleCode.RepairCrew)) return new(403, "access_forbidden");
        if (limit is < 1 or > 100 || state is not null && !PointStates.Contains(state, StringComparer.Ordinal)) return new(400, "validation_error");
        try
        {
            return await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
            {
                await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, token);
                await Anh02ReceiptAuthority.LockAsync(db, actor, project, token);
                if (!await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, role, token) || !await projectGuard(token))
                    Deny(403, "access_forbidden");
                var query = from current in Points.AsNoTracking()
                            join source in Observations.AsNoTracking() on current.Id equals source.Id
                            where current.ProjectId == project &&
                                (role == UserRoleCode.RepairCrew ? current.CrewId == actor : source.State != "DRAFT" &&
                                    (role != UserRoleCode.Supervisor || current.State == "CONFIRMED"))
                            select new { Point = current, Source = source };
                RepairWorkflowResult result;
                if (point is Guid id)
                {
                    var row = await query.SingleOrDefaultAsync(x => x.Point.Id == id, token);
                    if (row is null) Deny(404, "not_found");
                    var view = await PointViewAsync(row.Point, row.Source, token);
                    result = new(200, Value: view, Version: view.Version);
                }
                else
                {
                    if (parentTaskId is Guid parent) query = query.Where(x => x.Point.ParentTaskId == parent);
                    if (state is not null) query = query.Where(x => x.Point.State == state);
                    if (afterId is Guid after) query = query.Where(x => x.Point.Id.CompareTo(after) > 0);
                    var rows = await query.OrderBy(x => x.Point.Id).Take(limit + 1).ToArrayAsync(token);
                    var items = rows.Take(limit).Select(x => new FieldRepairPointListItem(x.Point.Id, x.Point.ParentTaskId,
                        x.Point.CrewId, x.Point.State, x.Source.State, x.Point.CreatedAt, Version(x.Point.RowVersion))).ToArray();
                    result = new(200, Value: new FieldRepairPointPage(items, rows.Length > limit ? items[^1].Id : null));
                }
                await tx.CommitAsync(token); return result;
            });
        }
        catch (Denied denial) { return denial.Result; }
    }

    private static FieldRepairPointView PointView(FieldRepairPoint point, FieldDiscovery source)
        => new(point.Id, point.ProjectId, point.ParentTaskId, point.ParentAssignmentId, point.CrewId,
            point.RuleVersion, point.State, source.State, source.DefectId, Version(point.RowVersion), point.CreatedAt,
            point.LatestAssessmentId, point.LatestSubmissionId, point.StartedAt, point.FinishedAt,
            point.OriginalWindowExpiresAt, point.ConfirmedAt, Version(source.RowVersion),
            point.StartedAt.HasValue ? "ONLINE_SERVER_OBSERVED" : "NOT_STARTED");
}
