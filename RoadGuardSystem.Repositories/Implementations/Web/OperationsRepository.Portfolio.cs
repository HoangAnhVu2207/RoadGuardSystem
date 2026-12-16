using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed class AgendaRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid TargetId { get; set; }
        public Guid? RouteId { get; set; }
        public DateTimeOffset? DueAt { get; set; }
        public string SourceKind { get; set; } = "";
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
    }

    public async Task<OperationsSummary> SummaryAsync(OperationsScope scope, CancellationToken token)
    {
        if (scope.ProjectIds.Length == 0)
            return new(scope.AsOf, new(0, 0, 0, 0, 0), []);

        await RequireTablesAsync(token, "CrewTaskRoutes", "CrewTaskRouteSections", "CrewTasks", "Defects", "NormalRepairPackages");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var totals = await db.Database.SqlQuery<OperationsProjectTotals>($"""
            SELECT p.Id AS ProjectId,p.ProjectCode,p.Name,
                (SELECT COUNT_BIG(*) FROM dbo.CrewTaskRoutes r WHERE r.ProjectId=p.Id AND EXISTS (
                    SELECT 1 FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id AND s.Ordinal=0)) AS Routes,
                (SELECT COUNT_BIG(*) FROM dbo.CrewTasks t WHERE t.ProjectId=p.Id AND t.State<>'COMPLETED') AS OpenCrewTasks,
                (SELECT COUNT_BIG(*) FROM dbo.Defects d WHERE d.ProjectId=p.Id AND d.Status IN (1,2)
                    AND d.DefectTypeCode<>'REPAIR_PATCH') AS OpenDefects,
                (SELECT COUNT_BIG(*) FROM dbo.NormalRepairPackages package WHERE package.ProjectId=p.Id
                    AND package.CurrentRevisionId IS NOT NULL AND package.State NOT IN ('CLOSED','WITHDRAWN')) AS OpenPackages
            FROM OPENJSON({projects}) WITH (Id uniqueidentifier '$') authorized
            JOIN dbo.Projects p ON p.Id=authorized.Id
            ORDER BY p.Name COLLATE Vietnamese_100_CI_AI,p.Id
            OFFSET 0 ROWS
            """).ToArrayAsync(token);
        return new(scope.AsOf, new(totals.LongLength, totals.Sum(row => row.Routes), totals.Sum(row => row.OpenCrewTasks),
            totals.Sum(row => row.OpenDefects), totals.Sum(row => row.OpenPackages)), totals);
    }

    public async Task<OperationsSlice<OperationsScheduleItem>> ScheduleAsync(OperationsScope scope,
        OperationsScheduleQuery query, OperationsCursor? after, CancellationToken token)
    {
        if (scope.ProjectIds.Length == 0)
            return Empty<OperationsScheduleItem>();

        await RequireTablesAsync(token, "CrewTasks", "DeadlineClocks");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var role = (byte)scope.Role;
        var rows = db.Database.SqlQuery<AgendaRow>($"""
            SELECT entry.Id,entry.ProjectId,entry.TargetId,entry.RouteId,entry.DueAt,entry.SourceKind,entry.Kind,entry.State,
                0 AS SortRank,entry.DueAt AS SortAt,entry.SourceOrder
            FROM (
                SELECT t.Id,t.ProjectId,t.Id AS TargetId,t.RouteId,t.EndsAt AS DueAt,'CREW_TASK' AS SourceKind,
                    t.Kind,t.State,0 AS SourceOrder
                FROM dbo.CrewTasks t WHERE t.Timing IS NULL AND t.State IN ('OFFERED','AWAITING_REPLACEMENT','ACCEPTED')
                UNION ALL
                SELECT clock.Id,clock.ProjectId,clock.TargetId,CAST(NULL AS uniqueidentifier),clock.CurrentDueAt,'DEADLINE_CLOCK',
                    CONVERT(varchar(12),clock.Kind),'OPEN',1
                FROM dbo.DeadlineClocks clock WHERE clock.CompletedAt IS NULL
                    AND clock.AppointedActorId={scope.ActorId} AND clock.AppointedRole={role}
            ) entry
            JOIN OPENJSON({projects}) WITH (Id uniqueidentifier '$') authorized ON authorized.Id=entry.ProjectId
            WHERE entry.DueAt>={query.From} AND entry.DueAt<{query.To}
            """);
        var (page, next) = await PageAsync(rows, scope, query.Limit, after, token);
        return new(page.Select(row => new OperationsScheduleItem(row.Id, row.ProjectId, row.TargetId, row.SourceKind,
            AgendaKind(row), row.State, row.RouteId, row.DueAt!.Value)).ToArray(), next);
    }

    public async Task<OperationsSlice<OperationsPriorityItem>> PrioritiesAsync(OperationsScope scope,
        OperationsPrioritiesQuery query, OperationsCursor? after, CancellationToken token)
    {
        if (scope.ProjectIds.Length == 0)
            return Empty<OperationsPriorityItem>();

        await RequireTablesAsync(token, "CrewTasks", "CrewTaskResults", "DeadlineClocks",
            "NormalRepairPackages", "NormalRepairPlanRevisions", "NormalRepairPlanItems", "NormalRepairRounds", "NormalRepairRoundItems");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var pm = scope.Role == UserRoleCode.ProjectManager;
        var role = (byte)scope.Role;
        var rows = db.Database.SqlQuery<AgendaRow>($"""
            SELECT entry.Id,entry.ProjectId,entry.TargetId,entry.RouteId,entry.DueAt,entry.SourceKind,entry.Kind,entry.State,
                CASE WHEN entry.DueAt<{scope.AsOf} THEN 0 WHEN entry.DueAt IS NOT NULL THEN 1 ELSE 2 END AS SortRank,
                entry.SortAt,entry.SourceOrder
            FROM (
                SELECT t.Id,t.ProjectId,t.Id AS TargetId,t.RouteId,t.EndsAt AS DueAt,'CREW_TASK' AS SourceKind,
                    t.Kind,t.State,t.EndsAt AS SortAt,0 AS SourceOrder
                FROM dbo.CrewTasks t
                WHERE {pm}=1 AND t.Timing IS NULL AND t.State IN ('OFFERED','AWAITING_REPLACEMENT','ACCEPTED')
                UNION ALL
                SELECT clock.Id,clock.ProjectId,clock.TargetId,CAST(NULL AS uniqueidentifier),clock.CurrentDueAt,'DEADLINE_CLOCK',
                    CONVERT(varchar(12),clock.Kind),'OPEN',clock.CurrentDueAt,1
                FROM dbo.DeadlineClocks clock WHERE clock.CompletedAt IS NULL
                    AND clock.AppointedActorId={scope.ActorId} AND clock.AppointedRole={role}
                UNION ALL
                SELECT r.Id,r.ProjectId,r.TaskId,t.RouteId,CAST(NULL AS datetimeoffset),'CREW_RESULT',r.Kind,r.State,r.ReceivedAt,2
                FROM dbo.CrewTaskResults r JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId
                WHERE {pm}=1 AND r.State='PENDING_PM' AND r.Kind<>'NORMAL'
                    AND (r.Kind<>'VERIFICATION' OR t.Kind<>'NORMAL' OR t.PackageId IS NULL)
                UNION ALL
                SELECT p.Id,p.ProjectId,p.Id,p.RouteId,CAST(NULL AS datetimeoffset),'REPAIR_PACKAGE','PLAN',p.State,rev.SubmittedAt,3
                FROM dbo.NormalRepairPackages p
                JOIN dbo.NormalRepairPlanRevisions rev ON rev.PackageId=p.Id AND rev.Id=p.CurrentRevisionId
                WHERE ({pm}=0 AND p.State='SUBMITTED') OR ({pm}=1 AND p.State IN ('RETURNED','APPROVED'))
                UNION ALL
                SELECT p.Id,p.ProjectId,p.Id,p.RouteId,CAST(NULL AS datetimeoffset),'REPAIR_PACKAGE','EXECUTION',p.State,rr.SubmittedAt,3
                FROM dbo.NormalRepairPackages p
                JOIN dbo.CrewTasks t ON t.ProjectId=p.ProjectId AND t.Id=p.TaskId AND t.State='SUBMITTED'
                JOIN dbo.NormalRepairRounds rr ON rr.TaskId=t.Id AND rr.Round=t.Round
                WHERE p.State='DISPATCHED' AND rr.SubmittedAt IS NOT NULL
                    AND EXISTS (
                        SELECT 1 FROM dbo.NormalRepairRoundItems i
                        JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=p.CurrentRevisionId
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                        WHERE i.TaskId=t.Id AND i.Round=t.Round
                    )
                    AND NOT EXISTS (
                        SELECT 1 FROM dbo.NormalRepairRoundItems i
                        JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=p.CurrentRevisionId
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                        WHERE i.TaskId=t.Id AND i.Round=t.Round AND NOT EXISTS (
                            SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.ResultId AND r.ProjectId=p.ProjectId
                                AND r.TaskId=i.TaskId AND r.AssignmentId=t.AssignmentId AND r.Round=i.Round
                                AND r.DefectId=i.DefectId AND r.Kind=i.Kind AND r.ResultJson IS NOT NULL
                        )
                    )
                    AND (
                        ({pm}=1 AND EXISTS (
                            SELECT 1 FROM dbo.NormalRepairRoundItems i JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=p.CurrentRevisionId
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                         WHERE i.TaskId=t.Id AND i.Round=t.Round AND i.Decision IS NULL
                        )) OR ({pm}=0 AND NOT EXISTS (
                            SELECT 1 FROM dbo.NormalRepairRoundItems i
                            JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=p.CurrentRevisionId
                                AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                            WHERE i.TaskId=t.Id AND i.Round<=t.Round
                                AND (i.Decision IS NULL OR i.Decision<>'ACCEPT' OR i.ReviewedBy IS NULL
                                    OR i.ReviewedAt IS NULL OR NOT EXISTS (
                                        SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.ResultId AND r.ProjectId=p.ProjectId
                                            AND r.TaskId=i.TaskId AND r.AssignmentId=t.AssignmentId AND r.Round=i.Round
                                            AND r.DefectId=i.DefectId AND r.Kind=i.Kind AND r.ResultJson IS NOT NULL
                                    ))
                                AND NOT EXISTS (SELECT 1 FROM dbo.NormalRepairRoundItems newer
                                    WHERE newer.TaskId=i.TaskId AND newer.DefectId=i.DefectId
                                        AND newer.Round>i.Round AND newer.Round<=t.Round)
                        ))
                    )
            ) entry
            JOIN OPENJSON({projects}) WITH (Id uniqueidentifier '$') authorized ON authorized.Id=entry.ProjectId
            """);
        var (page, next) = await PageAsync(rows, scope, query.Limit, after, token);
        return new(page.Select(row => new OperationsPriorityItem(row.Id, row.ProjectId, row.TargetId, row.SourceKind,
            AgendaKind(row), row.State, row.RouteId, row.DueAt, row.SortRank == 0)).ToArray(), next);
    }

    private static string AgendaKind(AgendaRow row) => row.SourceKind == "DEADLINE_CLOCK"
        ? Enum.Parse<DeadlineClockKind>(row.Kind).ToString() : row.Kind;
}
