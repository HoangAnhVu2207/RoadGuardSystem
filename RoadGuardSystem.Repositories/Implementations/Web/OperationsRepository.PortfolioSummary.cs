using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed record ProjectRow(Guid ProjectId, string ProjectCode, string Name, long OpenCrewTasks,
        long OpenDefects, long OpenPackages);
    private sealed record MapRow(Guid ProjectId, Guid RouteId, string GeometryVersion, string StartJson, string SectionIds);
    private sealed record PmRow(Guid ProjectId, long VerifiedDefects, long PendingResults, long AcceptedCrews, long SubmittedCrews);

    public async Task<OperationsSummary> SummaryAsync(OperationsScope scope, DateTimeOffset? from, DateTimeOffset? until,
        CancellationToken token)
    {
        var pm = scope.Role == UserRoleCode.ProjectManager;
        OperationsSummary Summary(OperationsProjectTotals[] rows)
        {
            var managers = rows.Select(r => r.Pm).OfType<OperationsPmCounts>().ToArray();
            var supervisors = rows.Select(r => r.Supervisor).OfType<OperationsSupervisorCounts>().ToArray();
            return new(scope.AsOf, new(rows.LongLength, rows.Sum(r => r.Routes), rows.Sum(r => r.OpenCrewTasks),
                rows.Sum(r => r.OpenDefects), rows.Sum(r => r.OpenPackages),
                pm ? new(managers.Sum(r => r.VerificationCases), managers.Sum(r => r.VerifiedDefects),
                    managers.Sum(r => r.PendingResults), managers.Sum(r => r.ReturnedPackages),
                    managers.Sum(r => r.AcceptedCrews), managers.Sum(r => r.SubmittedCrews),
                    managers.Sum(r => r.Missions), managers.Sum(r => r.CompleteMissions)) : null,
                pm ? null : new(supervisors.Sum(r => r.PendingApproval), supervisors.Sum(r => r.NewPlans),
                    supervisors.Sum(r => r.ResubmittedPlans), supervisors.Sum(r => r.PendingAcceptance))), rows, from, until);
        }

        if (scope.ProjectIds.Length == 0) return Summary([]);
        await RequireTablesAsync(token, "CrewTaskRoutes", "CrewTaskRouteSections", "CrewTasks", "Defects",
            "NormalRepairPackages", "NormalRepairPlanRevisions", "CrewTaskResults", "NormalRepairRounds",
            "NormalRepairRoundItems", "NormalRepairPlanItems", "ProjectRouteRevisionSections", "PointDefectLinks");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var totals = await db.Database.SqlQuery<ProjectRow>($"""
            SELECT p.Id AS ProjectId,p.ProjectCode,p.Name,
                (SELECT COUNT_BIG(*) FROM dbo.CrewTasks t WHERE t.ProjectId=p.Id AND t.State<>'COMPLETED') AS OpenCrewTasks,
                (SELECT COUNT_BIG(*) FROM dbo.Defects d WHERE d.ProjectId=p.Id AND d.Status IN (1,2)
                    AND d.DefectTypeCode<>'REPAIR_PATCH') AS OpenDefects,
                (SELECT COUNT_BIG(*) FROM dbo.NormalRepairPackages package WHERE package.ProjectId=p.Id
                    AND package.CurrentRevisionId IS NOT NULL AND package.State NOT IN ('CLOSED','WITHDRAWN')) AS OpenPackages
            FROM OPENJSON({projects}) WITH (Id uniqueidentifier '$') authorized
            JOIN dbo.Projects p ON p.Id=authorized.Id
            ORDER BY p.Name COLLATE Vietnamese_100_CI_AI,p.Id OFFSET 0 ROWS
            """).ToArrayAsync(token);
        var map = (await db.Database.SqlQuery<MapRow>($"""
            SELECT r.ProjectId,r.Id AS RouteId,r.GeometryVersion,COALESCE(JSON_QUERY(r.Centerline,'$[0]'),'[]') AS StartJson,
                (SELECT s.RoadSectionId AS Id FROM dbo.CrewTaskRouteSections s
                 WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id ORDER BY s.Ordinal FOR JSON PATH) AS SectionIds
            FROM dbo.CrewTaskRoutes r JOIN OPENJSON({projects}) WITH (Id uniqueidentifier '$') visible ON visible.Id=r.ProjectId
            WHERE EXISTS (SELECT 1 FROM dbo.CrewTaskRouteSections s WHERE s.ProjectId=r.ProjectId AND s.RouteId=r.Id AND s.Ordinal=0)
            ORDER BY r.Id OFFSET 0 ROWS
            """).ToArrayAsync(token)).ToLookup(r => r.ProjectId, r => new OperationsMapRoute(r.RouteId, r.GeometryVersion,
                ReadJson<double>(r.StartJson), ReadJson<LinkedId>(r.SectionIds).Select(s => s.Id).ToArray()));
        var warranties = (await db.Warranties.Where(w => scope.ProjectIds.Contains(w.ProjectId)).OrderBy(w => w.Id)
            .Select(w => new { w.ProjectId, w.Id, w.Scope, w.RoadSectionId, w.WarrantyEndDate, w.Status }).ToArrayAsync(token))
            .ToLookup(w => w.ProjectId, w => new OperationsWarranty(w.Id, w.Scope.ToApiCode(), w.RoadSectionId,
                w.WarrantyEndDate, w.Status.ToString().ToUpperInvariant()));

        // Reuse the same current-revision and acceptance predicates as the drill-down.
        var packages = (await PackageRows(scope, new()).Where(r => pm ? r.State == "RETURNED" : r.WaitingFor == "SUPERVISOR")
            .Select(r => new { r.ProjectId, r.State, r.Revision }).ToArrayAsync(token)).ToLookup(r => r.ProjectId);
        var managerCounts = pm ? await ManagerCountsAsync(scope, from, until, token) : null;
        return Summary(totals.Select(row =>
        {
            var id = row.ProjectId;
            var plans = packages[id].Where(p => p.State == "SUBMITTED").ToArray();
            var routes = map[id].ToArray();
            return new OperationsProjectTotals(id, row.ProjectCode, row.Name, routes.LongLength, row.OpenCrewTasks,
                row.OpenDefects, row.OpenPackages,
                pm ? managerCounts![id] with { ReturnedPackages = packages[id].LongCount() } : null,
                pm ? null : new(plans.LongLength, plans.LongCount(p => p.Revision == 1), plans.LongCount(p => p.Revision > 1),
                    packages[id].LongCount(p => p.State == "DISPATCHED")), routes, warranties[id].ToArray());
        }).ToArray());
    }

    private async Task<Dictionary<Guid, OperationsPmCounts>> ManagerCountsAsync(OperationsScope scope,
        DateTimeOffset? from, DateTimeOffset? until, CancellationToken token)
    {
        await RequireTablesAsync(token, "ReporterVerificationPoints", "DroneMissions", "DroneMissionClips",
            "DroneStripConfirmations", "DroneSupplementRequests");
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var cases = await (from point in db.Set<ReporterVerificationPoint>()
                           join incident in db.IncidentCases on point.CaseId equals incident.Id
                           where scope.ProjectIds.Contains(point.ProjectId) && point.ProjectId == incident.ProjectId &&
                               (incident.Status == IncidentCaseStatus.Open || incident.Status == IncidentCaseStatus.AwaitingEvidence) &&
                               db.Set<HuyCaseReportLink>().Any(l => l.CaseId == point.CaseId &&
                                   l.ReportId == point.ReportId && l.EndedAt == null)
                           select new { point.ProjectId, point.CaseId }).Distinct().GroupBy(p => p.ProjectId)
            .Select(g => new { Project = g.Key, Count = g.LongCount() }).ToDictionaryAsync(g => g.Project, g => g.Count, token);
        var rows = await db.Database.SqlQuery<PmRow>($"""
            SELECT p.Id AS ProjectId,
                (SELECT COUNT_BIG(*) FROM dbo.Defects d WHERE d.ProjectId=p.Id AND d.Status=2
                    AND d.DefectTypeCode<>'REPAIR_PATCH') AS VerifiedDefects,
                (SELECT COUNT_BIG(*) FROM dbo.CrewTaskResults r JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId
                 WHERE r.ProjectId=p.Id AND r.State='PENDING_PM' AND r.Kind<>'NORMAL'
                    AND (r.Kind<>'VERIFICATION' OR t.Kind<>'NORMAL' OR t.PackageId IS NULL)) AS PendingResults,
                progress.AcceptedCrews,progress.SubmittedCrews
            FROM OPENJSON({projects}) WITH (Id uniqueidentifier '$') p
            CROSS APPLY (
                SELECT COUNT_BIG(*) AS AcceptedCrews, COUNT_BIG(CASE WHEN team.Done=1 THEN 1 END) AS SubmittedCrews
                FROM (
                    SELECT MIN(CASE WHEN t.State IN ('SUBMITTED','COMPLETED') THEN 1 ELSE 0 END) AS Done
                    FROM dbo.CrewTasks t WHERE t.ProjectId=p.Id AND t.AcceptedAt IS NOT NULL
                        AND ({from} IS NULL OR t.AssignedAt>={from}) AND ({until} IS NULL OR t.AssignedAt<{until})
                    GROUP BY t.CrewId
                ) team
            ) progress
            """).ToArrayAsync(token);
        var missions = await new DroneMissionRepository(db, clock).ProgressAsync(scope.ProjectIds, from, until, token);
        return rows.ToDictionary(r => r.ProjectId, r => new OperationsPmCounts(cases.GetValueOrDefault(r.ProjectId),
            r.VerifiedDefects, r.PendingResults, 0, r.AcceptedCrews, r.SubmittedCrews,
            missions[r.ProjectId].LongCount(), missions[r.ProjectId].LongCount(done => done)));
    }
}
