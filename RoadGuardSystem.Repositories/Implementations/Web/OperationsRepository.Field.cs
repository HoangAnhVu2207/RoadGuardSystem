using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed class TaskRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid RouteId { get; set; }
        public Guid? CrewId { get; set; }
        public string? CrewName { get; set; }
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
        public DateTimeOffset DueAt { get; set; }
        public int Round { get; set; }
        public Guid? RevisionId { get; set; }
        public int? PolicyRevisionNo { get; set; }
        public Guid? PackageId { get; set; }
    }

    public async Task<OperationsSlice<OperationsTask>> TasksAsync(OperationsScope scope, OperationsTasksQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        await RequireTablesAsync(token, "CrewTasks", "CrewTaskRouteSections");
        var project = scope.ProjectIds[0];
        var pattern = SearchPattern(query.Search);
        var displayId = await DisplayCodes.FindAsync(db, "TASK", project, query.Search, token);
        var exactId = SearchId(query.Search);
        var rows = db.Database.SqlQuery<TaskRow>($"""
            SELECT t.Id, t.ProjectId, t.RouteId, t.CrewId, crew.DisplayName AS CrewName, t.Kind, t.State,
                t.RevisionId, policy.RevisionNo AS PolicyRevisionNo,
                t.EndsAt AS DueAt, t.Round, t.PackageId,
                CASE WHEN t.Timing IS NULL AND t.State IN ('OFFERED','AWAITING_REPLACEMENT','ACCEPTED')
                    THEN CASE WHEN t.EndsAt < {scope.AsOf} THEN 0 ELSE 1 END ELSE 2 END AS SortRank,
                t.EndsAt AS SortAt, 0 AS SourceOrder
            FROM dbo.CrewTasks t
            LEFT JOIN dbo.Users crew ON crew.Id=t.CrewId
            LEFT JOIN dbo.ProjectFastTrackPolicyRevisions policy ON policy.ProjectId=t.ProjectId AND policy.Id=t.RevisionId
            WHERE t.ProjectId={project}
                AND ({exactId} IS NULL OR t.Id={exactId} OR t.RouteId={exactId} OR t.CrewId={exactId} OR t.PackageId={exactId})
                AND ({exactId} IS NOT NULL OR {pattern} IS NULL OR t.Id={displayId}
                    OR CONVERT(nvarchar(36), t.Id) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(crew.DisplayName COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR EXISTS (
                        SELECT 1 FROM dbo.CrewTaskRouteSections s
                        JOIN dbo.RoadSections road ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
                        WHERE s.ProjectId=t.ProjectId AND s.RouteId=t.RouteId
                            AND (REPLACE(REPLACE(road.Name COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                            OR REPLACE(REPLACE(road.Code COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~')
                    ))
            """);
        if (query.RouteId is Guid route)
            rows = rows.Where(row => row.RouteId == route);
        if (query.CrewId is Guid crew)
            rows = rows.Where(row => row.CrewId == crew);
        if (query.Kind is string kind)
            rows = rows.Where(row => row.Kind == kind);
        if (query.State is string state)
            rows = rows.Where(row => row.State == state);
        if (query.From is DateTimeOffset from)
            rows = rows.Where(row => row.DueAt >= from);
        if (query.To is DateTimeOffset to)
            rows = rows.Where(row => row.DueAt < to);
        if (query.Priority is string priority)
        {
            var rank = priority switch { "OVERDUE" => 0, "DUE" => 1, _ => 2 };
            rows = rows.Where(row => row.SortRank == rank);
        }

        var (page, next) = await SearchPageAsync(rows, scope, query, after, "TASK",
            rows.Select(row => new SortRow<TaskRow> { Row = row, Date = row.DueAt }), token);
        var previews = await PreviewsAsync(scope, page.Select(row => new PreviewTarget(row.ProjectId, row.Id, TaskId: row.Id)), token);
        var codes = await DisplayCodes.MapAsync(db, "TASK", page.Select(row => row.Id), token);
        return new(page.Select(row => new OperationsTask(row.Id, row.ProjectId, row.RouteId, row.CrewId, row.CrewName,
            row.Kind, row.State, row.DueAt, row.Round, row.PackageId,
            row.SortRank switch { 0 => "OVERDUE", 1 => "DUE", _ => "OTHER" }, codes.GetValueOrDefault(row.Id),
            TaskTitle(row.Kind, codes.GetValueOrDefault(row.Id)), row.RevisionId, row.PolicyRevisionNo, previews.GetValueOrDefault(row.Id))).ToArray(), next);
    }

    private sealed class ResultRow : RankedRow
    {
        public Guid ProjectId { get; set; }
        public Guid TaskId { get; set; }
        public Guid RouteId { get; set; }
        public Guid? DefectId { get; set; }
        public Guid? CrewId { get; set; }
        public string? CrewName { get; set; }
        public string? Code { get; set; }
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
        public int Round { get; set; }
        public Guid? RevisionId { get; set; }
        public string ResultJson { get; set; } = "";
        public DateTimeOffset? AcceptedAt { get; set; }
        public byte? Severity { get; set; }
        public bool CanReview { get; set; }
    }

    public async Task<OperationsSlice<OperationsResult>> ResultsAsync(OperationsScope scope, OperationsResultsQuery query,
        OperationsCursor? after, CancellationToken token)
    {
        await RequireTablesAsync(token, "CrewTasks", "CrewTaskEvents", "CrewTaskResults", "CrewTaskRouteSections");
        var project = scope.ProjectIds[0];
        var supervisor = scope.Role == UserRoleCode.Supervisor;
        var pattern = SearchPattern(query.Search);
        var displayId = await DisplayCodes.FindAsync(db, "RESULT", project, query.Search, token);
        var exactId = SearchId(query.Search);
        var rows = db.Database.SqlQuery<ResultRow>($"""
            SELECT r.Id, r.ProjectId, r.TaskId, t.RouteId, t.RevisionId, r.ResultJson, r.DefectId, crew.Id AS CrewId,
                (SELECT MAX(review.ReviewedAt) FROM dbo.CrewTaskResultReviews review
                    WHERE review.ResultId=r.Id AND review.Decision='ACCEPT' AND r.State='ACCEPTED') AS AcceptedAt,
                (SELECT d.Severity FROM dbo.Defects d WHERE d.Id=r.DefectId AND d.ProjectId=r.ProjectId) AS Severity,
                crew.DisplayName AS CrewName, JSON_VALUE(r.ResultJson,'$.code') AS Code, r.Kind, r.State, r.Round,
                CAST(CASE WHEN {supervisor}=0 AND r.State='PENDING_PM' THEN 1 ELSE 0 END AS bit) AS CanReview,
                CASE WHEN r.State='PENDING_PM' THEN 0 ELSE 1 END AS SortRank, r.ReceivedAt AS SortAt, 0 AS SourceOrder
            FROM dbo.CrewTaskResults r
            JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId
            OUTER APPLY (
                SELECT TOP (1) e.CrewId FROM dbo.CrewTaskEvents e
                WHERE e.ProjectId=r.ProjectId AND e.TaskId=r.TaskId AND e.AssignmentId=r.AssignmentId AND e.CrewId IS NOT NULL
                ORDER BY e.[Version]
            ) assigned
            LEFT JOIN dbo.Users crew ON crew.Id=COALESCE(assigned.CrewId, CASE WHEN t.AssignmentId=r.AssignmentId THEN t.CrewId END)
            WHERE r.ProjectId={project} AND r.Kind<>'NORMAL'
                AND (r.Kind<>'VERIFICATION' OR t.Kind<>'NORMAL' OR t.PackageId IS NULL)
                AND ({supervisor}=0 OR (r.Kind='FAST_TRACK' AND r.State='ACCEPTED'))
                AND ({exactId} IS NULL OR r.Id={exactId} OR t.Id={exactId} OR r.DefectId={exactId}
                    OR t.RouteId={exactId} OR crew.Id={exactId} OR r.ClientResultId={exactId})
                AND ({exactId} IS NOT NULL OR {pattern} IS NULL OR r.Id={displayId}
                    OR CONVERT(nvarchar(36),r.Id) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR CONVERT(nvarchar(36),r.TaskId) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR CONVERT(nvarchar(36),r.DefectId) COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(crew.DisplayName COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR REPLACE(REPLACE(JSON_VALUE(r.ResultJson,'$.code') COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                    OR EXISTS (
                        SELECT 1 FROM dbo.CrewTaskRouteSections s JOIN dbo.RoadSections road
                            ON road.ProjectId=s.ProjectId AND road.Id=s.RoadSectionId
                        WHERE s.ProjectId=t.ProjectId AND s.RouteId=t.RouteId
                            AND (REPLACE(REPLACE(road.Name COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~'
                            OR REPLACE(REPLACE(road.Code COLLATE Latin1_General_100_BIN2,N'Đ',N'D'),N'đ',N'd') COLLATE Latin1_General_100_CI_AI LIKE {pattern} ESCAPE '~')
                    ))
            """);
        if (query.TaskId is Guid task)
            rows = rows.Where(row => row.TaskId == task);
        if (query.RouteId is Guid route)
            rows = rows.Where(row => row.RouteId == route);
        if (query.CrewId is Guid crew)
            rows = rows.Where(row => row.CrewId == crew);
        if (query.DefectId is Guid defect)
            rows = rows.Where(row => row.DefectId == defect);
        if (query.Kind is string kind)
            rows = rows.Where(row => row.Kind == kind);
        if (query.CanReview is bool canReview)
            rows = rows.Where(row => row.CanReview == canReview);
        if (query.From is DateTimeOffset from)
            rows = rows.Where(row => row.SortAt >= from);
        if (query.To is DateTimeOffset to)
            rows = rows.Where(row => row.SortAt < to);

        var (page, next) = await SearchPageAsync(rows, scope, query, after, "RESULT",
            rows.Select(row => new SortRow<ResultRow> { Row = row, Date = query.Sort == "ACCEPTEDATASC" || query.Sort == "ACCEPTEDATDESC" ? row.AcceptedAt : row.SortAt }), token);
        var codes = await DisplayCodes.MapAsync(db, "RESULT", page.Select(row => row.Id), token);
        var tasks = await DisplayCodes.MapAsync(db, "TASK", page.Select(row => row.TaskId), token);
        var defects = await DisplayCodes.MapAsync(db, "DEFECT", page.Where(row => row.DefectId.HasValue)
            .Select(row => row.DefectId!.Value), token);
        return new(page.Select(row => ResultCard(row) with
        {
            ResultCode = codes.GetValueOrDefault(row.Id),
            TaskCode = tasks.GetValueOrDefault(row.TaskId),
            DefectCode = row.DefectId is Guid id ? defects.GetValueOrDefault(id) : null,
            Severity = row.Severity is byte severity ? ((DefectSeverity)severity).ToString().ToUpperInvariant() : null,
            AcceptedAt = row.AcceptedAt
        }).ToArray(), next);
    }

    private static readonly JsonSerializerOptions CardJson = new(JsonSerializerDefaults.Web);
    private sealed record Photo(Guid FileId);
    private sealed record CardEvidence(ProjectFastTrackMeasurements? Measurements, Photo[]? Before, Photo[]? After,
        CrewTaskEvidence[]? EvidenceRefs);

    private static OperationsResult ResultCard(ResultRow row)
    {
        var evidence = JsonSerializer.Deserialize<CardEvidence>(row.ResultJson, CardJson);
        // W35 uses the admitted source ID from evidenceRefs, not captureOriginId.
        var refs = (evidence?.EvidenceRefs ?? []).Where(e => e.FileId != Guid.Empty && e.SourceId != Guid.Empty)
            .GroupBy(e => e.FileId).Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single());
        CrewTaskEvidence[] Photos(Photo[]? photos) => (photos ?? []).Where(p => refs.ContainsKey(p.FileId))
            .Select(p => refs[p.FileId]).ToArray();

        return new OperationsResult(row.Id, row.ProjectId, row.TaskId, row.RouteId, row.DefectId,
            row.CrewId, row.CrewName, row.Code, row.Kind, row.State, row.Round, row.SortAt, row.CanReview)
        {
            RevisionId = row.RevisionId,
            Measurements = evidence?.Measurements,
            Before = Photos(evidence?.Before),
            After = Photos(evidence?.After)
        };
    }
}
