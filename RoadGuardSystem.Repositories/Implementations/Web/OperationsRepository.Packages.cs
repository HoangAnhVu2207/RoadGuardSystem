using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed class PackageRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid RouteId { get; set; }
        public Guid PlanRevisionId { get; set; }
        public string? RouteName { get; set; }
        public int NormalCount { get; set; }
        public int FastTrackCount { get; set; }
        public int Revision { get; set; }
        public DateTimeOffset SubmittedAt { get; set; }
        public Guid? TaskId { get; set; }
        public int? Round { get; set; }
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
        public string? WaitingFor { get; set; }
        public string DefectsJson { get; set; } = "[]";
        public string CasesJson { get; set; } = "[]";
        public string SectionsJson { get; set; } = "[]";
    }

    private sealed record LinkedId(Guid Id);

    public async Task<OperationsSlice<OperationsPackage>> PackagesAsync(OperationsScope scope, OperationsPackagesQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        await RequireTablesAsync(token, "NormalRepairPackages", "NormalRepairPlanRevisions", "NormalRepairPlanItems",
            "NormalRepairRounds", "NormalRepairRoundItems", "CrewTasks", "CrewTaskResults", "PointDefectLinks",
            "CrewTaskRoutes", "CrewTaskRouteSections", "ProjectRouteRevisionSections", "IncidentCases",
            "CaseConclusions", "CaseConclusionDefects", "DefectSourceLinks", "CaseReportLinks");
        var displayId = await DisplayCodes.FindAsync(db, "PACKAGE", scope.ProjectIds[0], query.Search, token);
        var rows = PackageRows(scope, query, displayId);
        if (query.Queue is not null)
        {
            rows = rows.Where(row => row.WaitingFor == "SUPERVISOR");
            rows = query.Queue switch
            {
                "NEWPLANS" => rows.Where(row => row.State == "SUBMITTED" && row.Revision == 1),
                "RESUBMITTEDPLANS" => rows.Where(row => row.State == "SUBMITTED" && row.Revision > 1),
                "PENDINGACCEPTANCE" => rows.Where(row => row.State == "DISPATCHED"),
                _ => rows.Where(row => row.State == "SUBMITTED")
            };
        }
        var (page, next) = await SearchPageAsync(rows, scope, query, after, "PACKAGE",
            rows.Select(row => new SortRow<PackageRow> { Row = row, Date = row.SubmittedAt }), token);
        var previews = await PreviewsAsync(scope, page.SelectMany(row => ReadJson<LinkedId>(row.DefectsJson)
            .Select(defect => new PreviewTarget(row.ProjectId, row.Id, DefectId: defect.Id))), token);
        var codes = await DisplayCodes.MapAsync(db, "PACKAGE", page.Select(row => row.Id), token);
        return new(page.Select(row => new OperationsPackage(row.Id, row.ProjectId, row.RouteId, row.PlanRevisionId,
            row.Revision, row.SubmittedAt, row.TaskId, row.Round, row.Kind, row.State, row.WaitingFor,
            ReadJson<LinkedId>(row.DefectsJson).Select(value => value.Id).ToArray(),
            ReadJson<LinkedId>(row.CasesJson).Select(value => value.Id).ToArray(),
            ReadJson<OperationsPackageSection>(row.SectionsJson), codes.GetValueOrDefault(row.Id),
            row.RouteName, row.NormalCount, row.FastTrackCount, previews.GetValueOrDefault(row.Id))).ToArray(), next);
    }

    private static T[] ReadJson<T>(string data) => JsonSerializer.Deserialize<T[]>(data) ?? [];

    private IQueryable<PackageRow> PackageRows(OperationsScope scope, OperationsPackagesQuery query, Guid? displayId = null)
    {
        var projects = JsonSerializer.Serialize(scope.ProjectIds);
        var pattern = SearchPattern(query.Search);
        var exactId = SearchId(query.Search);
        return db.Database.SqlQuery<PackageRow>($"""
            SELECT p.Id,p.ProjectId,p.RouteId,rev.Id AS PlanRevisionId,task.Id AS TaskId,task.Round,
                p.State,rev.SubmittedAt,
                (SELECT road.Name FROM dbo.CrewTaskRouteSections s JOIN dbo.RoadSections road
                    ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
                    WHERE s.ProjectId=p.ProjectId AND s.RouteId=p.RouteId AND s.Ordinal=0) AS RouteName,
                (SELECT COUNT(*) FROM dbo.NormalRepairPlanItems i WHERE i.PackageId=p.Id AND i.RevisionId=rev.Id) AS NormalCount,
                (SELECT COUNT(DISTINCT r.Id) FROM OPENJSON(rev.FastTrackResultIds) WITH (Id uniqueidentifier '$') linked
                    JOIN dbo.CrewTaskResults r ON r.Id=linked.Id AND r.ProjectId=p.ProjectId AND r.Kind='FAST_TRACK') AS FastTrackCount,
                (SELECT COUNT(*) FROM dbo.NormalRepairPlanRevisions history WHERE history.PackageId=p.Id) AS Revision,
                CASE WHEN p.State='SUBMITTED' THEN 'SUPERVISOR'
                     WHEN p.State IN ('RETURNED','APPROVED') THEN 'PROJECT_MANAGER'
                     WHEN p.State='DISPATCHED' AND task.State IN ('OFFERED','ACCEPTED') THEN 'CREW'
                     WHEN p.State='DISPATCHED' AND task.State='AWAITING_REPLACEMENT' THEN 'PROJECT_MANAGER'
                     WHEN p.State='DISPATCHED' AND execution.RoundReady=1 AND EXISTS (
                         SELECT 1 FROM dbo.NormalRepairRoundItems i JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=rev.Id
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                         WHERE i.TaskId=task.Id AND i.Round=task.Round AND i.Decision IS NULL
                     ) THEN 'PROJECT_MANAGER'
                     WHEN p.State='DISPATCHED' AND execution.RoundReady=1 AND NOT EXISTS (
                         SELECT 1 FROM dbo.NormalRepairRoundItems i
                            JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=rev.Id
                                AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                            WHERE i.TaskId=task.Id AND i.Round<=task.Round
                                AND (i.Decision IS NULL OR i.Decision<>'ACCEPT' OR i.ReviewedBy IS NULL
                                    OR i.ReviewedAt IS NULL OR NOT EXISTS (
                                        SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.ResultId AND r.ProjectId=p.ProjectId
                                            AND r.TaskId=i.TaskId AND r.AssignmentId=task.AssignmentId AND r.Round=i.Round
                                            AND r.DefectId=i.DefectId AND r.Kind=i.Kind AND r.ResultJson IS NOT NULL
                                    ))
                                AND NOT EXISTS (SELECT 1 FROM dbo.NormalRepairRoundItems newer
                                    WHERE newer.TaskId=i.TaskId AND newer.DefectId=i.DefectId
                                        AND newer.Round>i.Round AND newer.Round<=task.Round)
                     ) THEN 'SUPERVISOR' END AS WaitingFor,
                category.Kind,defects.DefectsJson,cases.CasesJson,sections.SectionsJson,
                CASE WHEN p.State IN ('CLOSED','WITHDRAWN') THEN 1 ELSE 0 END AS SortRank,
                CASE WHEN p.State='DISPATCHED' AND currentRound.SubmittedAt IS NOT NULL THEN currentRound.SubmittedAt
                     ELSE rev.SubmittedAt END AS SortAt, 0 AS SourceOrder
            FROM OPENJSON({projects}) WITH (Id uniqueidentifier '$') selected
            JOIN dbo.NormalRepairPackages p ON p.ProjectId=selected.Id
            JOIN dbo.NormalRepairPlanRevisions rev ON rev.PackageId=p.Id AND rev.Id=p.CurrentRevisionId
            LEFT JOIN dbo.CrewTasks task ON task.ProjectId=p.ProjectId AND task.Id=p.TaskId
            LEFT JOIN dbo.NormalRepairRounds currentRound ON currentRound.TaskId=task.Id AND currentRound.Round=task.Round
            CROSS APPLY (
                SELECT CASE WHEN task.State='SUBMITTED' AND currentRound.SubmittedAt IS NOT NULL
                    AND EXISTS (
                        SELECT 1 FROM dbo.NormalRepairRoundItems i
                        JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=rev.Id
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                        WHERE i.TaskId=task.Id AND i.Round=task.Round
                    )
                    AND NOT EXISTS (
                        SELECT 1 FROM dbo.NormalRepairRoundItems i
                        JOIN dbo.NormalRepairPlanItems planItem ON planItem.PackageId=p.Id AND planItem.RevisionId=rev.Id
                            AND planItem.DefectId=i.DefectId AND planItem.Decision='PASS'
                        WHERE i.TaskId=task.Id AND i.Round=task.Round AND NOT EXISTS (
                            SELECT 1 FROM dbo.CrewTaskResults r WHERE r.Id=i.ResultId AND r.ProjectId=p.ProjectId
                                AND r.TaskId=i.TaskId AND r.AssignmentId=task.AssignmentId AND r.Round=i.Round
                                AND r.DefectId=i.DefectId AND r.Kind=i.Kind AND r.ResultJson IS NOT NULL
                        )
                    ) THEN 1 ELSE 0 END AS RoundReady
            ) execution
            CROSS APPLY (
                SELECT CASE WHEN NOT EXISTS (SELECT 1 FROM dbo.NormalRepairPlanItems i WHERE i.PackageId=p.Id AND i.RevisionId=rev.Id)
                    AND EXISTS (SELECT 1 FROM OPENJSON(rev.FastTrackResultIds)) THEN 'FAST_TRACK_ONLY' ELSE 'NORMAL' END AS Kind
            ) category
            CROSS APPLY (
                SELECT COALESCE((
                    SELECT included.DefectId AS Id
                    FROM (
                        SELECT i.DefectId FROM dbo.NormalRepairPlanItems i WHERE i.PackageId=p.Id AND i.RevisionId=rev.Id
                        UNION
                        SELECT r.DefectId FROM OPENJSON(rev.FastTrackResultIds) WITH (Id uniqueidentifier '$') entry
                        JOIN dbo.CrewTaskResults r ON r.ProjectId=p.ProjectId AND r.Id=entry.Id
                        WHERE r.DefectId IS NOT NULL
                    ) included
                    ORDER BY included.DefectId FOR JSON PATH
                ), N'[]') AS DefectsJson
            ) defects
            CROSS APPLY (
                SELECT COALESCE((
                    SELECT DISTINCT incident.Id
                    FROM OPENJSON(defects.DefectsJson) WITH (Id uniqueidentifier '$.Id') included
                    CROSS APPLY (
                        SELECT point.CaseId FROM dbo.PointDefectLinks point
                        WHERE point.ProjectId=p.ProjectId AND point.RouteId=p.RouteId AND point.DefectId=included.Id
                            AND point.EndedAt IS NULL
                        UNION ALL
                        SELECT conclusion.CaseId FROM dbo.CaseConclusionDefects link
                        JOIN dbo.CaseConclusions conclusion ON conclusion.Id=link.ConclusionId
                        WHERE link.DefectId=included.Id
                        UNION ALL
                        SELECT linked.CaseId FROM dbo.DefectSourceLinks source
                        JOIN dbo.CaseReportLinks linked ON linked.ReportId=source.ReportSourceId AND linked.EndedAt IS NULL
                        WHERE source.ProjectId=p.ProjectId AND source.DefectId=included.Id AND source.EndedAt IS NULL
                    ) source
                    JOIN dbo.IncidentCases incident ON incident.Id=source.CaseId AND incident.ProjectId=p.ProjectId
                    ORDER BY incident.Id FOR JSON PATH
                ), N'[]') AS CasesJson
            ) cases
            CROSS APPLY (
                SELECT COALESCE((
                    SELECT mapped.RoadSectionId,mapped.RoadSectionVersionId,mapped.FromM,mapped.ToM
                    FROM (
                        SELECT s.RoadSectionId,s.RoadSectionVersionId,s.FromM,s.ToM
                        FROM dbo.ProjectRouteRevisionSections s WHERE s.ProjectId=p.ProjectId AND s.RouteId=p.RouteId
                            AND s.GeometryVersion=rev.GeometryVersion
                        UNION
                        SELECT s.RoadSectionId,s.RoadSectionVersionId,s.FromM,s.ToM
                        FROM dbo.CrewTaskRoutes route JOIN dbo.CrewTaskRouteSections s ON s.ProjectId=route.ProjectId AND s.RouteId=route.Id
                        WHERE route.ProjectId=p.ProjectId AND route.Id=p.RouteId AND route.GeometryVersion=rev.GeometryVersion
                            AND NOT EXISTS (
                                SELECT 1 FROM dbo.ProjectRouteRevisionSections pinned WHERE pinned.ProjectId=p.ProjectId AND pinned.RouteId=p.RouteId
                                    AND pinned.GeometryVersion=rev.GeometryVersion
                            )
                    ) mapped
                    WHERE EXISTS (
                        SELECT 1 FROM dbo.NormalRepairPlanItems i WHERE i.PackageId=p.Id AND i.RevisionId=rev.Id
                            AND i.RoadSectionVersionId=mapped.RoadSectionVersionId
                    )
                    ORDER BY mapped.FromM,mapped.RoadSectionId FOR JSON PATH
                ), N'[]') AS SectionsJson
            ) sections
            WHERE ({query.RouteId} IS NULL OR p.RouteId={query.RouteId})
                AND ({query.State} IS NULL OR p.State={query.State})
                AND ({query.Kind} IS NULL OR category.Kind={query.Kind})
                AND ({query.CaseId} IS NULL OR EXISTS (
                    SELECT 1 FROM OPENJSON(cases.CasesJson) WITH (Id uniqueidentifier '$.Id') linked WHERE linked.Id={query.CaseId}
                ))
                AND ({query.DefectId} IS NULL OR EXISTS (
                    SELECT 1 FROM OPENJSON(defects.DefectsJson) WITH (Id uniqueidentifier '$.Id') linked WHERE linked.Id={query.DefectId}
                ))
                AND (({query.FromM} IS NULL AND {query.ToM} IS NULL) OR EXISTS (
                    SELECT 1 FROM OPENJSON(sections.SectionsJson) WITH (FromM float '$.FromM', ToM float '$.ToM') linked
                    WHERE ({query.FromM} IS NULL OR linked.ToM>{query.FromM}) AND ({query.ToM} IS NULL OR linked.FromM<{query.ToM})
                ))
                AND ({exactId} IS NULL OR p.Id={exactId} OR p.RouteId={exactId} OR rev.Id={exactId} OR p.TaskId={exactId}
                    OR EXISTS (SELECT 1 FROM OPENJSON(cases.CasesJson) WITH (Id uniqueidentifier '$.Id') linked WHERE linked.Id={exactId})
                    OR EXISTS (SELECT 1 FROM OPENJSON(defects.DefectsJson) WITH (Id uniqueidentifier '$.Id') linked WHERE linked.Id={exactId}))
                AND ({exactId} IS NOT NULL OR {pattern} IS NULL OR p.Id={displayId}
                    OR CONVERT(nvarchar(36),p.Id) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR EXISTS (
                        SELECT 1 FROM OPENJSON(cases.CasesJson) WITH (Id nvarchar(36) '$.Id') linked
                        WHERE linked.Id COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    )
                    OR EXISTS (
                        SELECT 1 FROM OPENJSON(defects.DefectsJson) WITH (Id nvarchar(36) '$.Id') linked
                        WHERE linked.Id COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    ))
            """);
    }
}
