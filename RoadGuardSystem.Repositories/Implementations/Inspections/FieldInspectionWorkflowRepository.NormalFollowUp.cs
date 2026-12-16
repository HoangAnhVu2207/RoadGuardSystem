using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed record NormalWithdrawal(Guid ActorId, DateTimeOffset WithdrawnAt, string Reason);

    private async Task<CrewTaskResponse> WithdrawNormalAsync(CrewTaskCommand command, NormalWithdrawalInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        var package = await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
        RequireCrewVersion(command, package.Tag);
        var reason = input.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000) Deny(422, "reason_required");
        if (package.CurrentRevisionId != input.PlanRevisionId) Deny(409, "plan_revision_conflict");
        if (package.TaskId.HasValue || package.State is not ("SUBMITTED" or "RETURNED" or "APPROVED"))
            Deny(409, "plan_not_withdrawable");
        var previousState = package.State;
        var items = await ReadNormalPlanItemsAsync(package, ct);
        var claims = await db.Database.SqlQuery<Guid>($"""
            SELECT DefectId AS [Value] FROM dbo.NormalRepairClaims WITH (UPDLOCK,HOLDLOCK)
            WHERE ProjectId={package.ProjectId} AND PackageId={package.Id} AND ReleasedAt IS NULL
            """).ToArrayAsync(ct);
        if (items.Length == 0 && !package.FastTrackOnly || !claims.ToHashSet().SetEquals(items.Select(item => item.DefectId)))
            Deny(409, "package_incomplete");
        await UpdateNormalPackageAsync(package, package.CurrentRevisionId, "WITHDRAWN", null, ct);
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairClaims SET ReleasedAt={now}
            WHERE ProjectId={package.ProjectId} AND PackageId={package.Id} AND ReleasedAt IS NULL
            """, ct) != items.Length) Deny(409, "package_incomplete");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairWithdrawals (PackageId,PlanRevisionId,ActorId,WithdrawnAt,Reason)
            VALUES ({package.Id},{package.CurrentRevisionId},{command.ActorId},{now},{reason})
            """, ct);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "normal_package_withdrawn",
            "NormalRepairPackage", package.Id, null, JsonSerializer.Serialize(new
            {
                previousState,
                input.PlanRevisionId,
                package.ProjectId,
                defectIds = claims.Order()
            }, Json), reason, "rc4.normal-plan", null,
            ["previousState", "planRevisionId", "projectId", "defectIds"]));
        await db.SaveChangesAsync(ct);
        return new(200, Value: NormalPlanHead(package), Version: package.Tag, ResourceId: package.Id);
    }

    private async Task<CrewTaskResponse> LinkNormalRecurrenceAsync(CrewTaskCommand command, NormalRecurrenceInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        var package = await LoadNormalPackageAsync(command.ProjectId!.Value, command.TaskId!.Value, ct);
        RequireCrewVersion(command, package.Tag);
        var reason = input.Reason?.Trim();
        if (string.IsNullOrWhiteSpace(reason) || reason.Length > 2000) Deny(422, "reason_required");
        if (input.NewDefectId == Guid.Empty || input.PreviousDefectId == Guid.Empty ||
            input.PreviousDefectId == input.NewDefectId) Deny(422, "validation_error");
        if (package.State != "CLOSED" || package.TaskId is null || package.ClosedAt is null)
            Deny(409, "genuine_recurrence_source_required");
        var defect = await db.Defects.FromSqlInterpolated($"""
            SELECT * FROM dbo.Defects WITH (UPDLOCK,HOLDLOCK)
            WHERE Id={input.NewDefectId} AND ProjectId={package.ProjectId}
            """).AsNoTracking().SingleOrDefaultAsync(ct);
        if (defect is null) Deny(404, "not_found");
        if (await db.Database.SqlQuery<Guid>($"""
            SELECT NewDefectId AS [Value] FROM dbo.NormalRepairRecurrences WHERE NewDefectId={input.NewDefectId}
            """).AnyAsync(ct)) Deny(409, "recurrence_already_linked");
        var proof = (await NormalRepairAcceptance.ReadAsync(db, package.ProjectId, [input.PreviousDefectId], ct))
            .Where(row => row.PackageId == package.Id).Select(row => row.AttemptId).Distinct().ToArray();
        if (proof.Length != 1 || defect.Status != DefectStatus.Verified || defect.DefectTypeCode == "REPAIR_PATCH" ||
            defect.ReportedAt is null || defect.ReportedAt <= package.ClosedAt || defect.ReportedAt > now ||
            !await db.Database.SqlQuery<Guid>($"""
                SELECT RoadSectionVersionId AS [Value] FROM dbo.CrewTaskRouteSections WHERE ProjectId={package.ProjectId}
                    AND RouteId={package.RouteId} AND RoadSectionVersionId={defect.RoadSectionVersionId}
                """).AnyAsync(ct) ||
            await NormalRepairDefectClaims.LockActiveOrClosed(db, package.ProjectId)
                .AnyAsync(row => row.DefectId == input.NewDefectId && row.Closed, ct))
            Deny(409, "genuine_recurrence_source_required");
        var receipt = new
        {
            input.NewDefectId,
            input.PreviousDefectId,
            PackageId = package.Id,
            PriorAttemptId = proof[0],
            LinkedAt = now,
            command.ActorId
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.NormalRepairRecurrences
                (NewDefectId,PreviousDefectId,PackageId,TaskId,PriorAttemptId,ActorId,LinkedAt,Reason)
            VALUES ({input.NewDefectId},{input.PreviousDefectId},{package.Id},{package.TaskId},{proof[0]},
                {command.ActorId},{now},{reason})
            """, ct);
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), command.ActorId, now, "normal_recurrence_linked",
            "Defect", input.NewDefectId, null, JsonSerializer.Serialize(receipt, Json), reason, "rc4.normal-plan", null,
            ["newDefectId", "previousDefectId", "packageId", "priorAttemptId", "linkedAt", "actorId"]));
        await db.SaveChangesAsync(ct);
        return new(200, Value: receipt, Version: package.Tag, ResourceId: input.NewDefectId);
    }
}
