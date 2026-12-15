using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewNormalRoundRow
    {
        public DateTimeOffset DueAt { get; set; }
        public DateTimeOffset? SubmittedAt { get; set; }
        public DateTimeOffset? NextDueAt { get; set; }
        public string? Timing { get; set; }
    }

    private sealed class CrewNormalItem
    {
        public Guid DefectId { get; set; }
        public string Kind { get; set; } = "";
        public Guid? PreviousAttemptId { get; set; }
        public Guid? PointId { get; set; }
        public Guid? SourceResultId { get; set; }
        public Guid? ResultId { get; set; }
        public string? Method { get; set; }
        public string? CheckIds { get; set; }
        public string? Reason { get; set; }
    }

    private sealed record CrewNormalRound(CrewNormalRoundRow Row, CrewNormalItem[] Items);
    private sealed record CrewNormalTarget(Guid PointId, Guid DefectId, Guid SourceResultId, CrewTaskPoint Point, string? Reason);
    private sealed record CrewNormalApprovedItem(Guid DefectId, string Method, bool Feasible, string[] CheckIds, string Kind, string? Reason);

    private static bool IsB5NormalTask(CrewTaskRow task) => task.Kind == "NORMAL" && task.PackageId.HasValue;

    private async Task<CrewNormalRound?> ReadCrewNormalRoundAsync(CrewTaskRow task, int round, CancellationToken ct)
    {
        if (!IsB5NormalTask(task)) return null;
        if (!await NormalRepairSchema.IsAvailableAsync(db, ct)) Deny(503, "service_unavailable");

        var row = await db.Database.SqlQuery<CrewNormalRoundRow>($"""
            SELECT r.DueAt,r.SubmittedAt,r.NextDueAt,r.Timing
            FROM dbo.NormalRepairRounds r
            JOIN dbo.NormalRepairPackages p ON p.TaskId=r.TaskId
            WHERE r.TaskId={task.Id} AND r.Round={round} AND p.Id={task.PackageId}
                AND p.ProjectId={task.ProjectId} AND p.RouteId={task.RouteId} AND p.State IN ('DISPATCHED','CLOSED')
            """).SingleOrDefaultAsync(ct);
        if (row is null) Deny(409, "package_incomplete");

        var items = await db.Database.SqlQuery<CrewNormalItem>($"""
            SELECT i.DefectId,i.Kind,i.PreviousAttemptId,i.PointId,i.SourceResultId,i.ResultId,
                planItem.Method,planItem.CheckIds,previous.Reason
            FROM dbo.NormalRepairRoundItems i
            JOIN dbo.NormalRepairPackages p ON p.TaskId=i.TaskId
            LEFT JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=p.CurrentRevisionId
                AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
            LEFT JOIN dbo.NormalRepairRoundItems previous ON previous.TaskId=i.TaskId AND previous.DefectId=i.DefectId
                AND previous.AttemptId=i.PreviousAttemptId
            WHERE i.TaskId={task.Id} AND i.Round={round}
            """).OrderBy(i => i.DefectId).ToArrayAsync(ct);
        if (items.Length == 0 || items.Any(i => i.Method is null || i.CheckIds is null)) Deny(409, "package_incomplete");

        return new(row, items);
    }

    private static CrewNormalTarget[] CrewNormalTargets(CrewTaskScope scope, CrewNormalRound round) =>
        round.Items.Where(item => item.Kind == "VERIFICATION").Select(item =>
        {
            var defect = scope.Defects.SingleOrDefault(value => value.DefectId == item.DefectId);
            if (defect is null || item.PointId is null || item.SourceResultId is null)
                throw new Denied(409, "package_incomplete");
            return new CrewNormalTarget(item.PointId.Value, item.DefectId, item.SourceResultId.Value, defect.Point, item.Reason);
        }).ToArray();

    private static bool MatchesCrewNormalReceipt(CrewNormalItem item, CrewSyncedRow row) =>
        item.ResultId == row.Id && item.DefectId == row.DefectId && item.Kind == row.Kind &&
        item.PointId == row.VerificationTargetId;

    private async Task<CrewTaskEvidence[]> ReadCrewNormalSourceEvidenceAsync(CrewTaskRow task, CancellationToken ct)
    {
        if (!await NormalRepairSchema.IsAvailableAsync(db, ct)) Deny(503, "service_unavailable");
        var sources = await db.Database.SqlQuery<string>($"""
            SELECT r.ResultJson AS [Value]
            FROM dbo.NormalRepairRoundItems active
            JOIN dbo.NormalRepairRoundItems original ON original.TaskId=active.TaskId AND original.DefectId=active.DefectId
                AND original.ResultId=active.SourceResultId AND original.Round<active.Round AND original.Kind='NORMAL'
            JOIN dbo.NormalRepairRounds previous ON previous.TaskId=original.TaskId AND previous.Round=original.Round
                AND previous.SubmittedAt IS NOT NULL
            JOIN dbo.CrewTaskResults r ON r.Id=original.ResultId AND r.TaskId=original.TaskId AND r.DefectId=original.DefectId
                AND r.Round=original.Round AND r.Kind=original.Kind AND r.PointId=active.PointId
            WHERE active.TaskId={task.Id} AND active.Round={task.Round} AND active.Kind='VERIFICATION'
                AND r.ProjectId={task.ProjectId} AND r.AssignmentId={task.AssignmentId}
            """).ToArrayAsync(ct);
        return sources.SelectMany(source => Decode<CrewReviewEvidence>(source).EvidenceRefs).Distinct().ToArray();
    }

    private async Task<bool> HasSubmittedCrewNormalEvidenceAsync(CrewTaskRow task, Guid fileId, CancellationToken ct)
    {
        if (!IsB5NormalTask(task) || !await NormalRepairSchema.IsAvailableAsync(db, ct) || !await HasCrewCaptureSchemaAsync(ct))
            return false;

        return await db.Database.SqlQuery<Guid>($"""
            SELECT r.Id AS [Value]
            FROM dbo.NormalRepairRounds n
            JOIN dbo.NormalRepairRoundItems i ON i.TaskId=n.TaskId AND i.Round=n.Round
            JOIN dbo.NormalRepairPackages p ON p.TaskId=n.TaskId AND p.Id={task.PackageId}
                AND p.ProjectId={task.ProjectId} AND p.RouteId={task.RouteId}
            JOIN dbo.CrewTaskResults r ON r.Id=i.ResultId AND r.TaskId=i.TaskId AND r.Round=i.Round AND r.DefectId=i.DefectId
                AND r.ProjectId=p.ProjectId AND r.AssignmentId={task.AssignmentId} AND r.Kind=i.Kind
            CROSS APPLY OPENJSON(r.ResultJson, '$.evidenceRefs') WITH (FileId uniqueidentifier '$.fileId') proof
            JOIN dbo.CrewTaskCaptureUploads u ON u.FileId=proof.FileId
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId AND s.ProjectId=r.ProjectId AND s.TaskId=r.TaskId
                AND s.AssignmentId=r.AssignmentId AND s.Round=r.Round
            WHERE n.TaskId={task.Id} AND n.SubmittedAt IS NOT NULL AND u.FileId={fileId}
            """).AnyAsync(ct);
    }
}
