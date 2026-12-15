using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Implementations.Repairs;

internal static class NormalRepairAcceptance
{
    internal sealed record Proof(Guid DefectId, Guid? ObligationId, Guid PackageId, Guid PlanRevisionId,
        Guid AttemptId, Guid ResultId, Guid RepairResultId, Guid ReviewedBy, DateTimeOffset ReviewedAt,
        Guid ClosedBy, DateTimeOffset ClosedAt, byte[] ResultHash, byte[] RepairHash);

    // Use the committed close and exact accepted line. Verification pins both the
    // original repair result and the separate current condition evidence.
    internal static async Task<Proof[]> ReadAsync(RoadGuardDbContext db, Guid project, Guid[] defects, CancellationToken ct)
    {
        if (defects.Length == 0 || !await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.NormalRepairObligationLinks', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairRounds', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.NormalRepairRoundItems', N'U') IS NOT NULL
                THEN 1 ELSE 0 END AS bit) AS [Value]
            """).SingleAsync(ct))
            return [];

        var keys = JsonSerializer.Serialize(defects);
        var formal = (byte)RepairObligationKind.FormalRepair;
        var rows = await db.Database.SqlQuery<Proof>($"""
            SELECT p.DefectId, o.Id AS ObligationId, p.PackageId, p.RevisionId AS PlanRevisionId, a.AttemptId,
                result.Id AS ResultId, repair.Id AS RepairResultId, a.ReviewedBy, a.ReviewedAt, package.ClosedBy, package.ClosedAt,
                HASHBYTES('SHA2_256', result.ResultJson) AS ResultHash, HASHBYTES('SHA2_256', repair.ResultJson) AS RepairHash
            FROM dbo.NormalRepairPackages package
            JOIN dbo.CrewTasks task ON task.Id=package.TaskId AND task.ProjectId=package.ProjectId
                AND task.RouteId=package.RouteId AND task.PackageId=package.Id AND task.Kind='NORMAL' AND task.State='COMPLETED'
            JOIN dbo.NormalRepairPlanRevisions revision ON revision.PackageId=package.Id AND revision.Id=package.CurrentRevisionId
                AND revision.State='APPROVED'
            JOIN dbo.NormalRepairPlanItems p ON p.PackageId=package.Id AND p.RevisionId=revision.Id AND p.Decision='PASS'
            JOIN dbo.NormalRepairClaims claim ON claim.PackageId=package.Id AND claim.ProjectId=package.ProjectId
                AND claim.DefectId=p.DefectId AND claim.ReleasedAt=package.ClosedAt
            JOIN dbo.NormalRepairRoundItems a ON a.TaskId=task.Id AND a.DefectId=p.DefectId AND a.[Round]<=task.[Round]
                AND a.Decision='ACCEPT' AND a.ReviewedBy IS NOT NULL AND a.ReviewedAt<=package.ClosedAt
            JOIN dbo.NormalRepairRounds roundInfo ON roundInfo.TaskId=a.TaskId AND roundInfo.[Round]=a.[Round]
                AND roundInfo.SubmittedAt<=a.ReviewedAt
            JOIN dbo.CrewTaskResults result ON result.Id=a.ResultId AND result.ProjectId=task.ProjectId AND result.TaskId=task.Id
                AND result.AssignmentId=task.AssignmentId AND result.[Round]=a.[Round] AND result.DefectId=p.DefectId
                AND result.Kind=a.Kind AND result.ReceivedAt<=roundInfo.SubmittedAt
            JOIN dbo.CrewTaskResults repair ON repair.Id=COALESCE(a.SourceResultId,result.Id) AND repair.ProjectId=task.ProjectId
                AND repair.TaskId=task.Id AND repair.AssignmentId=task.AssignmentId AND repair.DefectId=p.DefectId
                AND repair.Kind='NORMAL' AND repair.PointId IS NOT NULL
            LEFT JOIN dbo.NormalRepairObligationLinks l ON l.PackageId=package.Id AND l.DefectId=p.DefectId
            LEFT JOIN dbo.RepairObligations o ON o.Id=l.ObligationId AND o.ProjectId=package.ProjectId
                AND o.DefectId=p.DefectId AND o.Kind={formal} AND o.CurrentRepairItemId IS NULL
                AND o.EffectiveResolutionHeadDecisionId IS NULL AND o.EffectiveResolutionDecisionId IS NULL
            WHERE package.ProjectId={project} AND package.State='CLOSED' AND package.ClosedBy IS NOT NULL
                AND (l.ObligationId IS NULL OR o.Id IS NOT NULL AND NOT EXISTS (
                    SELECT 1 FROM dbo.ObligationResponsibilities owner WHERE owner.ObligationId=o.Id
                        AND owner.CurrentProjectId<>package.ProjectId))
                AND EXISTS (SELECT 1 FROM OPENJSON({keys}) ids WHERE TRY_CONVERT(uniqueidentifier,ids.[value])=p.DefectId)
                AND NOT EXISTS (SELECT 1 FROM dbo.NormalRepairRoundItems newer WHERE newer.TaskId=a.TaskId
                    AND newer.DefectId=a.DefectId AND newer.[Round]>a.[Round] AND newer.[Round]<=task.[Round])
                AND (a.Kind='NORMAL' OR (a.Kind='VERIFICATION' AND a.PointId=result.PointId AND a.PointId=repair.PointId AND EXISTS (
                    SELECT 1 FROM dbo.NormalRepairRoundItems initial
                    JOIN dbo.NormalRepairRounds initialRound ON initialRound.TaskId=initial.TaskId AND initialRound.[Round]=initial.[Round]
                    WHERE initial.TaskId=a.TaskId AND initial.DefectId=a.DefectId AND initial.Kind='NORMAL'
                        AND initial.Decision='VERIFY_AGAIN' AND initial.ResultId=repair.Id
                        AND initial.[Round]=repair.[Round] AND initial.[Round]<a.[Round]
                        AND repair.ReceivedAt<=initialRound.SubmittedAt AND initialRound.SubmittedAt<=initial.ReviewedAt
                        AND initial.ReviewedAt<a.ReviewedAt)))
            """).ToArrayAsync(ct);

        return rows.OrderBy(row => row.DefectId).ThenBy(row => row.ObligationId).ThenBy(row => row.PackageId).ToArray();
    }
}
