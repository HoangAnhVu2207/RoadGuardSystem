using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<CrewTaskResponse> ConfirmFastTrackOnlyPackageAsync(CrewTaskCommand command,
        NormalPackageRow package, DateTimeOffset now, CancellationToken ct)
    {
        RequireCrewVersion(command, package.Tag);
        var input = (NormalPackageConfirmInput)command.Input!;
        if (input.Round.HasValue) Deny(422, "plan_invalid");
        if (input.PlanRevisionId != package.CurrentRevisionId || package.State != "SUBMITTED")
            Deny(409, "package_incomplete");
        var revision = await ReadNormalPlanRevisionAsync(package, ct);
        var ids = Decode<Guid[]>(revision.FastTrackResultIds);
        if (ids.Length == 0 || revision.State != "SUBMITTED") Deny(409, "package_incomplete");
        await RequireNormalFastTrackAsync(package.ProjectId, package.RouteId, ids, [], package.Id, ct);

        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPlanRevisions SET State='APPROVED'
            WHERE PackageId={package.Id} AND Id={package.CurrentRevisionId} AND State='SUBMITTED'
            """, ct) != 1 ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.NormalRepairPackages
                SET State='CLOSED', ClosedAt={now}, ClosedBy={command.ActorId}, [Version]=[Version]+1
                WHERE ProjectId={package.ProjectId} AND Id={package.Id} AND CurrentRevisionId={input.PlanRevisionId}
                    AND FastTrackOnly=1 AND TaskId IS NULL AND [Version]={package.Version} AND State='SUBMITTED'
                """, ct) != 1)
            Deny(412, "concurrency_conflict");

        var id = Guid.NewGuid();
        var detail = JsonSerializer.Serialize(new
        {
            packageId = package.Id,
            package.ProjectId,
            package.RouteId,
            input.PlanRevisionId,
            fastTrackResultIds = ids,
            closedAt = now
        }, Json);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "fast_track_package_closed",
            "NormalRepairPackage", package.Id, null, detail, null, "rc4.normal-execution", id,
            ["packageId", "projectId", "routeId", "planRevisionId", "fastTrackResultIds", "closedAt"]));
        db.OutboxMessages.Add(OutboxMessage.Create(id, "fast_track.repair_package.closed.v1", now, null, detail));
        await ReporterRepairPublication.PublishAsync(db, package.ProjectId, [], ids, now, id, ct);
        await db.SaveChangesAsync(ct);

        var tag = CrewVersionTag(package.Version + 1);
        return new(200, Value: new
        {
            PackageId = package.Id,
            Kind = NormalPackageKind(package),
            State = "CLOSED",
            RouteReleased = false,
            Version = tag,
            ClosedAt = now,
            ClosedBy = command.ActorId
        }, Version: tag, ResourceId: package.Id);
    }

    private async Task<CrewTaskResponse> ConfirmNormalPackageAsync(CrewTaskCommand command, NormalPackageRow package,
        CrewTaskRow task, NormalExecutionRound round, NormalExecutionItem[] history, DateTimeOffset now, CancellationToken ct)
    {
        RequireCrewVersion(command, package.Tag);
        var input = (NormalPackageConfirmInput)command.Input!;
        var latest = LatestNormalExecutionItems(history);
        var active = latest.Where(item => item.Round == task.Round).ToArray();
        if (input.PlanRevisionId != package.CurrentRevisionId || input.Round != task.Round ||
            package.State != "DISPATCHED" || !NormalRoundSubmitted(task, round, active) || !latest.All(NormalLineAccepted))
            Deny(409, "package_incomplete");

        var roster = await db.Database.SqlQuery<Guid>($"""
            SELECT i.DefectId AS [Value]
            FROM dbo.NormalRepairPlanItems i
            JOIN dbo.NormalRepairPlanRevisions r ON r.Id=i.RevisionId AND r.PackageId=i.PackageId AND r.State='APPROVED'
            WHERE i.PackageId={package.Id} AND i.RevisionId={package.CurrentRevisionId} AND i.Decision='PASS'
            """).ToArrayAsync(ct);
        if (!roster.ToHashSet().SetEquals(latest.Select(item => item.DefectId)) ||
            latest.Any(item => !HasNormalRepairSource(history, item)))
            Deny(409, "package_incomplete");
        var revision = await ReadNormalPlanRevisionAsync(package, ct);
        var fastTrackResultIds = Decode<Guid[]>(revision.FastTrackResultIds);
        await RequireNormalFastTrackAsync(package.ProjectId, package.RouteId, fastTrackResultIds, roster, package.Id, ct);

        // A pre-existing pinned legacy item, independently resolved obligation or
        // changed owner cannot be overwritten by the package confirmation.
        var linked = await db.Database.SqlQuery<Guid>($"""
            SELECT ObligationId AS [Value] FROM dbo.NormalRepairObligationLinks WHERE PackageId={package.Id}
            """).ToArrayAsync(ct);
        if (linked.Length > 0 && await db.Set<RepairObligation>().AnyAsync(o => linked.Contains(o.Id) &&
            (o.Kind != RepairObligationKind.FormalRepair || o.CurrentRepairItemId != null ||
             o.EffectiveResolutionHeadDecisionId != null || o.EffectiveResolutionDecisionId != null ||
             o.SafetyResolutionId != null ||
             db.Set<ObligationResponsibility>().Any(r => r.ObligationId == o.Id && r.CurrentProjectId != package.ProjectId)), ct))
            Deny(409, "package_incomplete");

        var activeClaims = await db.Database.SqlQuery<Guid>($"""
            SELECT DefectId AS [Value] FROM dbo.NormalRepairClaims
            WHERE ProjectId={package.ProjectId} AND PackageId={package.Id} AND ReleasedAt IS NULL
            """).ToArrayAsync(ct);
        if (!activeClaims.ToHashSet().SetEquals(roster)) Deny(409, "package_incomplete");

        var releasedClaims = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairClaims SET ReleasedAt={now}
            WHERE ProjectId={package.ProjectId} AND PackageId={package.Id} AND ReleasedAt IS NULL
            """, ct);
        if (releasedClaims != roster.Length ||
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                DELETE FROM dbo.CrewTaskRouteHolds
                WHERE ProjectId={package.ProjectId} AND RouteId={package.RouteId} AND TaskId={task.Id}
                """, ct) != 1 ||
            !await ProjectFastTrackPolicyPins.ReleaseAsync(db, package.ProjectId, task.Id, now, ct))
            Deny(409, "package_incomplete");

        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairPackages
            SET State='CLOSED', ClosedAt={now}, ClosedBy={command.ActorId}, [Version]=[Version]+1
            WHERE ProjectId={package.ProjectId} AND Id={package.Id} AND CurrentRevisionId={input.PlanRevisionId}
                AND TaskId={task.Id} AND [Version]={package.Version} AND State='DISPATCHED'
            """, ct) != 1)
            Deny(412, "concurrency_conflict");

        task.State = "COMPLETED";
        task.Version++;
        await SaveCrewTaskAsync(task, ct);
        await WriteCrewEventAsync(task, command, now, null, ct);

        var id = Guid.NewGuid();
        var detail = JsonSerializer.Serialize(new
        {
            packageId = package.Id,
            projectId = package.ProjectId,
            routeId = package.RouteId,
            taskId = task.Id,
            planRevisionId = package.CurrentRevisionId,
            round = task.Round,
            attemptIds = latest.Select(item => item.AttemptId).Order(),
            resultIds = latest.Select(item => item.ResultId!.Value).Order(),
            obligationIds = linked.Order(),
            fastTrackResultIds,
            closedAt = now
        }, Json);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "normal_package_closed", "NormalRepairPackage",
            package.Id, null, detail, null, "rc4.normal-execution", id,
            ["packageId", "projectId", "routeId", "taskId", "planRevisionId", "round", "attemptIds", "resultIds",
                "obligationIds", "fastTrackResultIds", "closedAt"]));
        db.OutboxMessages.Add(OutboxMessage.Create(id, "normal.repair_package.closed.v1", now, null, detail));
        await ReporterRepairPublication.PublishAsync(db, package.ProjectId, roster, fastTrackResultIds, now, id, ct);
        await db.SaveChangesAsync(ct);

        var tag = CrewVersionTag(package.Version + 1);
        return new(200, Value: new
        {
            PackageId = package.Id,
            TaskId = task.Id,
            State = "CLOSED",
            task.Round,
            RouteReleased = true,
            Version = tag,
            ClosedAt = now,
            ClosedBy = command.ActorId
        }, Version: tag, ResourceId: package.Id);
    }

    private static bool HasNormalRepairSource(NormalExecutionItem[] history, NormalExecutionItem item) =>
        item.Kind == "NORMAL" ? item.ResultPointId.HasValue : item.Kind == "VERIFICATION" &&
        item.PointId.HasValue && item.PointId == item.ResultPointId && item.SourceResultId.HasValue &&
        history.Any(source => source.Round < item.Round && source.DefectId == item.DefectId && source.Kind == "NORMAL" &&
            source.ResultId == item.SourceResultId && source.ResultPointId == item.PointId && source.ResultJson is not null &&
            source.Decision == "VERIFY_AGAIN");
}
