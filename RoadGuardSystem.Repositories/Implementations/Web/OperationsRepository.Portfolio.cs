using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Clocks;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;
using RoadGuardSystem.Repositories.Implementations.Surveys;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private class AgendaRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid? CrewId { get; set; }
        public string? CrewName { get; set; }
        public Guid TargetId { get; set; }
        public Guid? RouteId { get; set; }
        public DateTimeOffset? DueAt { get; set; }
        public string SourceKind { get; set; } = "";
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
    }

    private sealed class ScheduleRow : AgendaRow
    {
        public DateOnly LocalDate { get; set; }
        public Guid? OperatorId { get; set; }
        public string? OperatorName { get; set; }
        public Guid? DroneId { get; set; }
    }

    public async Task<OperationsSlice<OperationsScheduleItem>> ScheduleAsync(OperationsScope scope,
        OperationsScheduleQuery query, OperationsCursor? after, CancellationToken token)
    {
        if (scope.ProjectIds.Length == 0)
            return new([], null, []);

        await RequireTablesAsync(token, "CrewTasks", "DeadlineClocks", "DroneMissions");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var role = (byte)scope.Role;
        var rows = db.Database.SqlQuery<ScheduleRow>($"""
            SELECT taskCard.CrewId, crew.DisplayName AS CrewName, entry.Id,entry.ProjectId,entry.TargetId,entry.RouteId,entry.DueAt,entry.SourceKind,entry.Kind,entry.State,
                CAST(SWITCHOFFSET(entry.DueAt,'+07:00') AS date) AS LocalDate,
                0 AS SortRank,entry.DueAt AS SortAt,entry.SourceOrder,entry.OperatorId,entry.OperatorName,entry.DroneId
            FROM (
                SELECT t.Id,t.ProjectId,t.Id AS TargetId,t.RouteId,t.EndsAt AS DueAt,'CREW_TASK' AS SourceKind,
                    t.Kind,t.State,0 AS SourceOrder,CAST(NULL AS uniqueidentifier) AS OperatorId,
                    CAST(NULL AS nvarchar(256)) AS OperatorName,CAST(NULL AS uniqueidentifier) AS DroneId
                FROM dbo.CrewTasks t WHERE t.Timing IS NULL AND t.State IN ('OFFERED','AWAITING_REPLACEMENT','ACCEPTED')
                UNION ALL
                SELECT clock.Id,clock.ProjectId,clock.TargetId,CAST(NULL AS uniqueidentifier),clock.CurrentDueAt,'DEADLINE_CLOCK',
                    CONVERT(varchar(12),clock.Kind),'OPEN',1,NULL,NULL,NULL
                FROM dbo.DeadlineClocks clock WHERE clock.CompletedAt IS NULL
                    AND clock.AppointedActorId={scope.ActorId} AND clock.AppointedRole={role}
                UNION ALL
                SELECT m.Id,m.ProjectId,m.Id,m.RouteId,m.DueAt,'DRONE_MISSION','DRONE_MISSION',m.State,2,
                    m.OperatorId,u.DisplayName,m.DroneId
                FROM dbo.DroneMissions m LEFT JOIN dbo.Users u ON u.Id=m.OperatorId
                WHERE {scope.Role == UserRoleCode.ProjectManager}=1 AND m.State IN ('OFFERED','ACCEPTED')
            ) entry
            JOIN OPENJSON({projects}) WITH (Id uniqueidentifier '$') authorized ON authorized.Id=entry.ProjectId
            LEFT JOIN dbo.CrewTasks taskCard ON entry.SourceKind='CREW_TASK' AND taskCard.ProjectId=entry.ProjectId AND taskCard.Id=entry.Id
            LEFT JOIN dbo.Users crew ON crew.Id=taskCard.CrewId
            WHERE entry.DueAt>={query.From} AND entry.DueAt<{query.To}
            """);
        var (page, next) = await PageAsync(rows, scope, query.Limit, after, token);
        var groups = await rows.GroupBy(row => new { row.LocalDate, row.SourceKind, row.Kind })
            .Select(g => new { g.Key.LocalDate, g.Key.SourceKind, g.Key.Kind, Count = g.Count() }).ToArrayAsync(token);
        var counts = groups.GroupBy(g => new { g.LocalDate, Kind = AgendaKind(g.SourceKind, g.Kind) })
            .OrderBy(g => g.Key.LocalDate).ThenBy(g => g.Key.Kind, StringComparer.Ordinal)
            .Select(g => new OperationsDayCount(g.Key.LocalDate, g.Key.Kind, g.Sum(item => item.Count))).ToArray();
        var names = await new DroneMissionRepository(db, clock).DroneNames(page.Select(row => row.DroneId), token);
        var previews = await PreviewsAsync(scope, page.Where(row => row.SourceKind is "CREW_TASK" or "CREW_RESULT")
            .Select(row => row.SourceKind == "CREW_TASK" ? new PreviewTarget(row.ProjectId, row.Id, TaskId: row.Id)
                : new PreviewTarget(row.ProjectId, row.Id, ResultId: row.Id)), token);
        var tasks = await DisplayCodes.MapAsync(db, "TASK", page.Where(r => r.SourceKind == "CREW_TASK").Select(r => r.Id), token);
        var missions = await DisplayCodes.MapAsync(db, "MISSION", page.Where(r => r.SourceKind == "DRONE_MISSION").Select(r => r.Id), token);
        return new(page.Select(row => new OperationsScheduleItem(row.Id, row.ProjectId, row.TargetId, row.SourceKind,
            AgendaKind(row), row.State, row.RouteId, row.DueAt!.Value, row.SourceKind == "DRONE_MISSION" ? row.Id : null,
            row.OperatorId, row.OperatorName, row.DroneId, row.DroneId is Guid id ? names.GetValueOrDefault(id) : null,
            row.SourceKind == "CREW_TASK" ? tasks.GetValueOrDefault(row.Id) : null,
            row.SourceKind == "DRONE_MISSION" ? missions.GetValueOrDefault(row.Id) : null,
            row.SourceKind == "CREW_TASK" ? TaskTitle(row.Kind, tasks.GetValueOrDefault(row.Id)) : null,
            row.CrewId, row.CrewName, previews.GetValueOrDefault(row.Id))).ToArray(), next, counts);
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
            SELECT taskCard.CrewId, crew.DisplayName AS CrewName, entry.Id,entry.ProjectId,entry.TargetId,entry.RouteId,entry.DueAt,entry.SourceKind,entry.Kind,entry.State,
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
            LEFT JOIN dbo.CrewTasks taskCard ON entry.SourceKind='CREW_TASK' AND taskCard.ProjectId=entry.ProjectId AND taskCard.Id=entry.Id
            LEFT JOIN dbo.Users crew ON crew.Id=taskCard.CrewId
            """);
        var (page, next) = await PageAsync(rows, scope, query.Limit, after, token);
        var previews = await PreviewsAsync(scope, page.Where(row => row.SourceKind is "CREW_TASK" or "CREW_RESULT")
            .Select(row => row.SourceKind == "CREW_TASK" ? new PreviewTarget(row.ProjectId, row.Id, TaskId: row.Id)
                : new PreviewTarget(row.ProjectId, row.Id, ResultId: row.Id)), token);
        var tasks = await DisplayCodes.MapAsync(db, "TASK", page.Where(r => r.SourceKind == "CREW_TASK").Select(r => r.Id), token);
        return new(page.Select(row => new OperationsPriorityItem(row.Id, row.ProjectId, row.TargetId, row.SourceKind,
            AgendaKind(row), row.State, row.RouteId, row.DueAt, row.SortRank == 0,
            row.SourceKind == "CREW_TASK" ? TaskTitle(row.Kind, tasks.GetValueOrDefault(row.Id)) : null,
            row.CrewId, row.CrewName, previews.GetValueOrDefault(row.Id))).ToArray(), next);
    }

    private static string AgendaKind(AgendaRow row) => AgendaKind(row.SourceKind, row.Kind);

    private static string AgendaKind(string sourceKind, string kind) => sourceKind == "DEADLINE_CLOCK"
        ? Enum.Parse<DeadlineClockKind>(kind).ToString() : kind;

    internal static string TaskTitle(string kind, string? code) => code is null ? kind : $"{kind} ? {code}";
}
