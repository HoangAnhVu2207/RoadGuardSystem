using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewReviewRow
    {
        public Guid Id { get; set; }
        public Guid? DefectId { get; set; }
        public Guid? PointId { get; set; }
        public string Kind { get; set; } = "";
        public string State { get; set; } = "";
        public string? Severity { get; set; }
        public string ResultJson { get; set; } = "";
        public long Version { get; set; }
    }

    private sealed record CrewReviewBeforePhoto(Guid FileId, Guid CaptureOriginId, CrewResultCaptureInput Capture);
    private sealed record CrewReviewAfterPhoto(Guid FileId, Guid CaptureOriginId, DateTimeOffset CapturedAt);
    private sealed record CrewReviewEvidence(string? Code, ProjectFastTrackMeasurements? Measurements, CrewResultCaptureInput? Point,
        CrewReviewBeforePhoto[] Before, CrewReviewAfterPhoto[] After, CrewTaskEvidence[] EvidenceRefs, CrewResultTiming Timing,
        string? Outcome, string? Note);

    private async Task<CrewTaskResponse> ReadCrewResultsAsync(CrewTaskCommand command, CrewTaskRow task, CancellationToken ct)
    {
        var input = (CrewTaskListQuery)command.Input!;
        Guid after = default;
        if (input.Limit is < 1 or > 100 || input.Cursor is not null &&
            (!Guid.TryParseExact(input.Cursor, "D", out after) || after == Guid.Empty))
            Deny(400, "bad_request");

        await RequireCrewResultSchemaAsync(ct);
        var supervisor = command.Role == UserRoleCode.Supervisor;
        var query = db.Database.SqlQuery<CrewReviewRow>($"""
            SELECT Id,DefectId,PointId,Kind,State,Severity,ResultJson,[Version]
            FROM dbo.CrewTaskResults WHERE ProjectId={task.ProjectId} AND TaskId={task.Id} AND Kind<>'NORMAL'
            """);
        if (IsB5NormalTask(task)) query = query.Where(row => row.Kind != "VERIFICATION");
        if (supervisor) query = query.Where(row => row.Kind == "FAST_TRACK" && row.State == "ACCEPTED");
        if (input.Cursor is not null) query = query.Where(row => row.Id.CompareTo(after) > 0);
        var rows = await query.OrderBy(row => row.Id).Take(input.Limit + 1).ToArrayAsync(ct);
        var page = rows.Take(input.Limit).ToArray();
        var severities = await ReadConfirmedCrewSeveritiesAsync(task.ProjectId, page, ct);
        var resultCodes = await DisplayCodes.MapAsync(db, "RESULT", page.Select(row => row.Id), ct);
        var defectCodes = await DisplayCodes.MapAsync(db, "DEFECT", page.Select(row => row.DefectId).OfType<Guid>(), ct);
        var taskCode = await DisplayCodes.GetAsync(db, "TASK", task.Id, ct);
        var items = page.Select(row =>
        {
            var evidence = Decode<CrewReviewEvidence>(row.ResultJson);
            return new
            {
                ResultId = row.Id,
                ResultCode = resultCodes.GetValueOrDefault(row.Id),
                TaskId = task.Id,
                TaskCode = taskCode,
                DefectCode = row.DefectId is Guid id ? defectCodes.GetValueOrDefault(id) : null,
                row.DefectId,
                row.PointId,
                row.Kind,
                evidence.Code,
                task.RevisionId,
                evidence.Measurements,
                evidence.Before,
                evidence.After,
                row.State,
                Version = CrewVersionTag(row.Version),
                evidence.EvidenceRefs,
                Severity = ConfirmedCrewSeverity(row, severities),
                evidence.Timing,
                evidence.Point,
                evidence.Outcome,
                evidence.Note,
                CanReview = !supervisor && row.State == "PENDING_PM"
            };
        }).ToArray();
        return new(200, Value: new
        {
            Items = items,
            NormalReviewReady = task.Kind == "NORMAL" && task.Status == CrewTaskState.Submitted,
            NextCursor = rows.Length > input.Limit ? page[^1].Id.ToString("D") : null
        });
    }

    private async Task<CrewTaskResponse> ReviewCrewResultAsync(CrewTaskCommand command, DateTimeOffset now, CancellationToken ct)
    {
        await RequireCrewResultSchemaAsync(ct);
        if (await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskResultReviews', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
            """).SingleAsync(ct) == 0)
            Deny(503, "service_unavailable");

        var input = (CrewTaskResultReviewInput)command.Input!;
        var project = command.ProjectId!.Value;
        var resultId = command.TaskId!.Value;
        var row = await db.Database.SqlQuery<CrewReviewRow>($"""
            SELECT r.Id,r.DefectId,r.PointId,r.Kind,r.State,r.Severity,r.ResultJson,r.[Version]
            FROM dbo.CrewTaskResults r WITH (UPDLOCK,HOLDLOCK)
            JOIN dbo.CrewTasks t ON t.ProjectId=r.ProjectId AND t.Id=r.TaskId
            WHERE r.ProjectId={project} AND r.Id={resultId} AND r.Kind<>'NORMAL'
                AND NOT (t.Kind='NORMAL' AND t.PackageId IS NOT NULL AND r.Kind='VERIFICATION')
            """).SingleOrDefaultAsync(ct);
        if (row is null) Deny(404, "not_found");
        RequireCrewVersion(command, CrewVersionTag(row.Version));
        if (row.State != "PENDING_PM") Deny(409, "result_not_ready");

        var state = input.Decision switch
        {
            "ACCEPT" => "ACCEPTED",
            "VERIFY_AGAIN" => "VERIFICATION_REQUIRED",
            "TO_NORMAL" when row.Kind == "FAST_TRACK" => "TO_NORMAL",
            _ => null
        };
        var reason = input.Reason?.Trim();
        if (state is null || reason is { Length: > 2000 } || input.Severity is not null && !IsCrewReviewSeverity(input.Severity))
            Deny(422, "validation_error");
        if (input.Decision != "ACCEPT" && string.IsNullOrWhiteSpace(reason)) Deny(422, "reason_required");
        if (input.Decision == "TO_NORMAL" && row.DefectId is null) Deny(409, "result_not_ready");
        if (input.Decision == "VERIFY_AGAIN" && (row.PointId is not Guid pointId || pointId == Guid.Empty ||
            Decode<CrewReviewEvidence>(row.ResultJson).Point is null))
            Deny(409, "result_not_ready");

        var severities = await ReadConfirmedCrewSeveritiesAsync(project, [row], ct);
        var confirmedSeverity = ConfirmedCrewSeverity(row, severities);
        var severity = input.Decision == "VERIFY_AGAIN" ? confirmedSeverity : input.Severity ?? confirmedSeverity;
        if (input.Decision == "ACCEPT" && row.DefectId.HasValue && severity is null)
            Deny(422, "validation_error");

        var persistedSeverity = input.Decision == "VERIFY_AGAIN" ? row.Severity : severity;
        var version = row.Version + 1;
        var changed = await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskResults SET State={state}, Severity={persistedSeverity}, [Version]={version}
            WHERE ProjectId={project} AND Id={resultId} AND [Version]={row.Version} AND State='PENDING_PM'
            """, ct);
        if (changed != 1) Deny(412, "concurrency_conflict");
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.CrewTaskResultReviews (ResultId,[Version],ActorId,Decision,Severity,Reason,ReviewedAt)
            VALUES ({resultId},{version},{command.ActorId},{input.Decision},{severity},{reason},{now})
            """, ct);

        if (state == "TO_NORMAL")
            await MaterializeNormalDefectAsync(project, row, command.ActorId, severity, reason!, now, ct);
        if (row.PointId.HasValue)
            await RecordFieldReviewAsync(project, resultId, row.PointId.Value, state, ct);
        var tag = CrewVersionTag(version);
        var value = new Dictionary<string, object?>
        {
            ["resultId"] = resultId,
            ["state"] = state,
            ["defectId"] = row.DefectId,
            ["version"] = tag,
            ["severity"] = severity
        };
        if (input.Decision == "VERIFY_AGAIN")
        {
            value["sourceResultId"] = resultId;
            value["pointId"] = row.PointId;
        }

        return new(200, Value: value, Version: tag, ResourceId: resultId);
    }

    private async Task<(CrewTaskTarget Target, CrewTaskEvidence[] Evidence)> ReadCrewVerificationSourceAsync(
        Guid project, Guid routeId, Guid sourceResultId, Guid pointId, CancellationToken ct)
    {
        await RequireCrewResultSchemaAsync(ct);
        var resultJson = await db.Database.SqlQuery<string>($"""
            SELECT result.ResultJson AS [Value]
            FROM dbo.CrewTaskResults AS result
            INNER JOIN dbo.CrewTasks AS task ON task.ProjectId=result.ProjectId AND task.Id=result.TaskId
            WHERE result.ProjectId={project} AND task.RouteId={routeId} AND result.Id={sourceResultId}
                AND result.PointId={pointId} AND result.State='VERIFICATION_REQUIRED'
                AND NOT (task.Kind='NORMAL' AND task.PackageId IS NOT NULL AND result.Kind='VERIFICATION')
            """).SingleOrDefaultAsync(ct);
        if (resultJson is null) Deny(422, "invalid_scope");

        var evidence = Decode<CrewReviewEvidence>(resultJson);
        if (evidence.Point is null) Deny(422, "invalid_scope");
        var point = new CrewTaskPoint(evidence.Point.Latitude, evidence.Point.Longitude, evidence.Point.AccuracyMeters);
        var parent = await RecheckParentAsync(project, routeId, sourceResultId, pointId, ct);
        return (new CrewTaskTarget(pointId, sourceResultId, point, parent?.CaseId, parent?.ReportId), evidence.EvidenceRefs);
    }

    private async Task<Dictionary<Guid, DefectSeverity>> ReadConfirmedCrewSeveritiesAsync(Guid project, CrewReviewRow[] rows,
        CancellationToken ct)
    {
        var defectIds = rows.Where(row => !IsCrewReviewSeverity(row.Severity) && row.DefectId.HasValue)
            .Select(row => row.DefectId!.Value).Distinct().ToArray();
        if (defectIds.Length == 0) return [];
        return await db.Defects.AsNoTracking().Where(defect => defect.ProjectId == project && defectIds.Contains(defect.Id) &&
            defect.Severity != DefectSeverity.Unknown)
            .Select(defect => new { defect.Id, defect.Severity }).ToDictionaryAsync(defect => defect.Id, defect => defect.Severity, ct);
    }

    private static string? ConfirmedCrewSeverity(CrewReviewRow row, Dictionary<Guid, DefectSeverity> severities)
    {
        if (IsCrewReviewSeverity(row.Severity)) return row.Severity;
        return row.DefectId is Guid id && severities.TryGetValue(id, out var severity) ? severity.ToString().ToUpperInvariant() : null;
    }

    private static bool IsCrewReviewSeverity(string? severity) => severity is "LOW" or "MEDIUM" or "HIGH" or "CRITICAL";
}
