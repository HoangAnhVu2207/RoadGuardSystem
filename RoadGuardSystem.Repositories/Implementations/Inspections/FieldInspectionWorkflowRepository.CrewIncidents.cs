using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Spatial;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewIncidentRow
    {
        public Guid Id { get; set; }
        public Guid ClientResultId { get; set; }
        public Guid? DefectId { get; set; }
        public Guid? LocalDefectId { get; set; }
        public Guid? VerificationTargetId { get; set; }
        public string DefectCode { get; set; } = "";
        public string State { get; set; } = "";
        public string Reason { get; set; } = "";
        public string RejectionCode { get; set; } = "";
        public bool BeforeLockProven { get; set; }
        public string BeforeOriginIds { get; set; } = "[]";
        public string SourceIds { get; set; } = "[]";
        public string? Anchor { get; set; }
        public Guid? VerificationAttemptId { get; set; }
        public DateTimeOffset? RequestedAt { get; set; }
        public string? ConditionEvidence { get; set; }
        public string? Decision { get; set; }
        public long Version { get; set; }
        public bool Open => State is "OPEN" or "VERIFY_REQUIRED" or "REVIEW_REQUIRED";
    }

    private sealed class CrewIncidentCandidate
    {
        public Guid? DefectId { get; set; }
        public Guid? LocalDefectId { get; set; }
        public Guid? VerificationTargetId { get; set; }
        public string DefectCode { get; set; } = "";
        public string RejectionCode { get; set; } = "";
        public string BeforeIds { get; set; } = "";
    }

    private sealed class CrewIncidentEvent
    {
        public Guid IncidentId { get; set; }
        public long Version { get; set; }
        public Guid ActorId { get; set; }
        public string State { get; set; } = "";
        public DateTimeOffset At { get; set; }
        public string Detail { get; set; } = "";
    }

    private async Task<object[]> ReadCrewIncidentPmViewsAsync(CrewTaskRow task, CrewIncidentRow[] rows, CancellationToken ct)
    {
        if (rows.Length == 0) return [];
        var history = await db.Database.SqlQuery<CrewIncidentEvent>($"""
            SELECT e.IncidentId, e.[Version], e.ActorId, e.State, e.At, e.Detail
            FROM dbo.CrewTaskIncidentEvents e JOIN dbo.CrewTaskIncidents i ON i.Id=e.IncidentId
            WHERE i.ProjectId={task.ProjectId} AND i.TaskId={task.Id} AND i.AssignmentId={task.AssignmentId} AND i.Round={task.Round}
            """).OrderBy(e => e.Version).ToArrayAsync(ct);
        var byIncident = history.ToLookup(e => e.IncidentId);
        return rows.Select(row =>
        {
            var view = JsonSerializer.SerializeToElement(CrewIncidentView(row, UserRoleCode.ProjectManager,
                task.Status == CrewTaskState.Accepted), Json).Deserialize<Dictionary<string, object>>(Json)!;
            view["history"] = byIncident[row.Id].Select(e => new
            {
                e.Version,
                e.ActorId,
                e.State,
                e.At,
                Detail = Decode<JsonElement>(e.Detail)
            }).ToArray();
            return (object)view;
        }).ToArray();
    }

    private async Task<bool> HasCrewIncidentEvidenceAsync(CrewTaskRow task, Guid fileId, CancellationToken ct) =>
        await HasCrewIncidentSchemaAsync(ct) && await db.Database.SqlQuery<Guid>($"""
            SELECT i.Id AS [Value]
            FROM dbo.CrewTaskIncidents i JOIN dbo.CrewTaskIncidentEvents e ON e.IncidentId=i.Id
            CROSS APPLY OPENJSON(e.Detail, '$.evidence') WITH (FileId uniqueidentifier '$.fileId') evidence
            WHERE i.ProjectId={task.ProjectId} AND i.TaskId={task.Id} AND i.AssignmentId={task.AssignmentId}
                AND evidence.FileId={fileId} AND e.State='REVIEW_REQUIRED'
            """).AnyAsync(ct);

    private Task<bool> HasCrewIncidentSchemaAsync(CancellationToken ct) => db.Database.SqlQueryRaw<bool>("""
        SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CrewTaskIncidents', N'U') IS NOT NULL
            AND OBJECT_ID(N'dbo.CrewTaskIncidentCandidates', N'U') IS NOT NULL
            AND OBJECT_ID(N'dbo.CrewTaskIncidentEvents', N'U') IS NOT NULL
            AND COL_LENGTH(N'dbo.CrewTaskCaptureSources', N'Purpose') >= 17 THEN 1 ELSE 0 END AS bit) AS [Value]
        """).SingleAsync(ct);

    private async Task<CrewIncidentRow[]> ReadCrewIncidentsAsync(CrewTaskRow task, int round, CancellationToken ct) =>
        task.AssignmentId.HasValue && await HasCrewIncidentSchemaAsync(ct)
            ? await CrewIncidents(task, round).OrderBy(row => row.Id).ToArrayAsync(ct)
            : [];

    private IQueryable<CrewIncidentRow> CrewIncidents(CrewTaskRow task, int round) =>
        db.Database.SqlQuery<CrewIncidentRow>($"""
            SELECT Id, ClientResultId, DefectId, LocalDefectId, VerificationTargetId, DefectCode, State, Reason, RejectionCode,
                BeforeLockProven, BeforeOriginIds, SourceIds, Anchor, VerificationAttemptId, RequestedAt, ConditionEvidence, Decision, [Version]
            FROM dbo.CrewTaskIncidents
            WHERE ProjectId={task.ProjectId} AND TaskId={task.Id} AND AssignmentId={task.AssignmentId} AND Round={round}
            """);

    private static object CrewIncidentView(CrewIncidentRow row, UserRoleCode role, bool mayWrite) => new
    {
        IncidentId = row.Id,
        row.ClientResultId,
        row.DefectId,
        row.LocalDefectId,
        row.VerificationTargetId,
        Code = row.DefectCode,
        row.State,
        row.Reason,
        row.RejectionCode,
        row.Decision,
        row.BeforeLockProven,
        row.VerificationAttemptId,
        row.RequestedAt,
        Point = row.Anchor is null ? null : Decode<CrewTaskPoint>(row.Anchor),
        ConditionEvidence = row.ConditionEvidence is null ? [] : Decode<CrewTaskEvidence[]>(row.ConditionEvidence),
        Actions = !mayWrite ? [] : (role, row.State) switch
        {
            (UserRoleCode.ProjectManager, "OPEN") when row.Anchor is not null => new[] { "REQUEST_VERIFICATION" },
            (UserRoleCode.ProjectManager, "REVIEW_REQUIRED") when row.BeforeLockProven => ["REQUEST_VERIFICATION", "CONCLUDE"],
            (UserRoleCode.ProjectManager, "REVIEW_REQUIRED") => ["REQUEST_VERIFICATION"],
            (UserRoleCode.RepairCrew, "VERIFY_REQUIRED") => ["SUBMIT_VERIFICATION"],
            _ => []
        },
        Version = CrewVersionTag(row.Version)
    };

    private async Task RecordCrewIncidentCandidateAsync(CrewTaskRow task, Guid batchId, CrewResultEntryInput? entry,
        CrewResultReceipt receipt, CancellationToken ct)
    {
        if (entry is not { Kind: "FAST_TRACK", Before: not null, Code: not null } ||
            !FixedDefectCatalog.Contains(entry.Code) || entry.Code == "REPAIR_PATCH" ||
            receipt.Status != "REJECTED" || receipt.RecoveryAction != "CHECK_BEFORE_SOURCE" ||
            !CrewResultRules.IsValidPhotoCount(entry.Before.Length) ||
            entry.Before.Any(photo => photo is null || photo.CaptureOriginId == Guid.Empty))
            return;
        var before = entry.Before.Select(photo => photo.CaptureOriginId).ToArray();
        if (before.Distinct().Count() != before.Length || !await HasCrewIncidentSchemaAsync(ct)) return;
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        if (entry.DefectId is Guid defect && !scope.Defects.Any(d => d.DefectId == defect && d.Code == entry.Code) ||
            entry.VerificationTargetId is Guid target && !scope.Targets.Any(t => t.PointId == target))
            return;
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskIncidentCandidates
                (TaskId, AssignmentId, Round, BatchId, ClientResultId, DefectId, LocalDefectId, VerificationTargetId,
                 DefectCode, RejectionCode, BeforeIds)
            VALUES ({task.Id}, {task.AssignmentId}, {task.Round}, {batchId}, {entry.ClientResultId}, {entry.DefectId},
                {entry.LocalDefectId}, {entry.VerificationTargetId}, {entry.Code}, {receipt.Code}, {JsonSerializer.Serialize(before, Json)})
            """, ct);
    }

    private async Task<CrewIncidentRow?> MatchCrewIncidentAsync(CrewTaskRow task, CrewResultEntryInput? entry, CancellationToken ct)
    {
        if (entry is null || !await HasCrewIncidentSchemaAsync(ct)) return null;
        var fast = entry.Kind == "FAST_TRACK";
        var rows = await CrewIncidents(task, task.Round).Where(row => row.State != "RECOVERED" &&
            (row.ClientResultId == entry.ClientResultId ||
             entry.VerificationTargetId.HasValue && row.VerificationTargetId == entry.VerificationTargetId ||
             fast && (entry.DefectId.HasValue && row.DefectId == entry.DefectId ||
                      entry.LocalDefectId.HasValue && row.LocalDefectId == entry.LocalDefectId))).ToArrayAsync(ct);
        return rows.OrderBy(row => row.State == "CONCLUDED" ? 0 : 1).FirstOrDefault();
    }

    private static bool IsOriginalCrewIncidentResult(CrewIncidentRow row, CrewResultEntryInput entry) =>
        row.Open && entry.Kind == "FAST_TRACK" && row.ClientResultId == entry.ClientResultId && row.DefectId == entry.DefectId &&
        row.LocalDefectId == entry.LocalDefectId && row.VerificationTargetId == entry.VerificationTargetId &&
        row.DefectCode == entry.Code && entry.Before is not null &&
        entry.Before.All(p => p is not null) &&
        Decode<Guid[]>(row.BeforeOriginIds).Order().SequenceEqual(entry.Before.Select(p => p.CaptureOriginId).Order());

    private async Task RecoverCrewIncidentAsync(CrewTaskRow task, CrewIncidentRow row, CrewResultReceipt receipt,
        DateTimeOffset now, CancellationToken ct)
    {
        row.State = "RECOVERED";
        await SaveCrewIncidentAsync(task, row, task.CrewId!.Value, now, new { receipt.ResultId }, ct);
    }

    private async Task<CrewTaskResponse> WriteCrewIncidentAsync(CrewTaskCommand command, CrewTaskRow task,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!await HasCrewIncidentSchemaAsync(ct)) Deny(503, "service_unavailable");
        if (task.Status != CrewTaskState.Accepted) Deny(409, "incident_state_conflict");
        if (command.Input is CrewIncidentReportInput report)
            return await ReportCrewIncidentAsync(command, task, report, now, ct);

        var action = (CrewIncidentAction)command.Input!;
        var row = await CrewIncidents(task, task.Round).SingleOrDefaultAsync(item => item.Id == action.IncidentId, ct);
        if (row is null) Deny(404, "not_found");
        RequireCrewVersion(command, CrewVersionTag(row.Version));
        switch (action.Input)
        {
            case CrewIncidentVerificationRequest request:
                if (row.State is not ("OPEN" or "REVIEW_REQUIRED")) Deny(409, "incident_state_conflict");
                if (row.Anchor is null) Deny(409, "incident_location_unverified");
                row.State = "VERIFY_REQUIRED";
                row.VerificationAttemptId = Guid.NewGuid();
                row.RequestedAt = now;
                row.ConditionEvidence = null;
                await SaveCrewIncidentAsync(task, row, command.ActorId, now, new
                {
                    Reason = IncidentReason(request.Reason),
                    row.VerificationAttemptId
                }, ct);
                break;
            case CrewIncidentVerificationSubmission submission:
                if (row.State != "VERIFY_REQUIRED" || row.VerificationAttemptId != submission.VerificationAttemptId ||
                    row.RequestedAt is null || row.Anchor is null)
                    Deny(409, "incident_state_conflict");
                var photos = await ReadCrewIncidentVerificationAsync(task, submission.VerificationAttemptId,
                    row.RequestedAt.Value, submission.Photos, Decode<CrewTaskPoint>(row.Anchor), now, ct);
                if (photos.Error is not null) Deny(photos.Error == "file_not_ready" ? 409 : 422, photos.Error);
                row.State = "REVIEW_REQUIRED";
                row.ConditionEvidence = JsonSerializer.Serialize(photos.Evidence, Json);
                await SaveCrewIncidentAsync(task, row, command.ActorId, now, new { Evidence = photos.Evidence, row.VerificationAttemptId }, ct);
                break;
            case CrewIncidentConclusion conclusion:
                await ConcludeCrewIncidentAsync(task, row, command.ActorId, conclusion, now, ct);
                break;
        }
        return new(200, Value: CrewIncidentView(row, command.Role, true),
            Version: CrewVersionTag(row.Version), ResourceId: row.Id);
    }

    private async Task<CrewTaskResponse> ReportCrewIncidentAsync(CrewTaskCommand command, CrewTaskRow task,
        CrewIncidentReportInput input, DateTimeOffset now, CancellationToken ct)
    {
        RequireCrewVersion(command, task.Tag);
        if (input.Round != task.Round || input.BatchId == Guid.Empty || input.ClientResultId == Guid.Empty ||
            input.Reason is not ("BEFORE_FILE_CORRUPTED" or "BEFORE_FILE_LOST" or "BEFORE_PROOF_UNUSABLE") ||
            input.BeforeCaptureOriginIds is not { Length: >= 3 and <= 5 })
            Deny(422, "validation_error");
        var candidate = await db.Database.SqlQuery<CrewIncidentCandidate>($"""
            SELECT DefectId, LocalDefectId, VerificationTargetId, DefectCode, RejectionCode, BeforeIds
            FROM dbo.CrewTaskIncidentCandidates WHERE TaskId={task.Id} AND AssignmentId={task.AssignmentId}
                AND Round={task.Round} AND BatchId={input.BatchId} AND ClientResultId={input.ClientResultId}
            """).SingleOrDefaultAsync(ct);
        if (candidate is null || !input.BeforeCaptureOriginIds.ToHashSet().SetEquals(Decode<Guid[]>(candidate.BeforeIds)) ||
            input.BeforeCaptureOriginIds.Distinct().Count() != input.BeforeCaptureOriginIds.Length)
            Deny(422, "incident_source_unavailable");
        if (await CrewIncidents(task, task.Round).AnyAsync(row => row.ClientResultId == input.ClientResultId ||
            row.State != "RECOVERED" &&
            (candidate.DefectId.HasValue && row.DefectId == candidate.DefectId ||
             candidate.LocalDefectId.HasValue && row.LocalDefectId == candidate.LocalDefectId ||
             candidate.VerificationTargetId.HasValue && row.VerificationTargetId == candidate.VerificationTargetId), ct) ||
            await CrewResults(task, task.Round).AnyAsync(row => row.ClientResultId == input.ClientResultId ||
                candidate.VerificationTargetId.HasValue && row.VerificationTargetId == candidate.VerificationTargetId ||
                row.Kind == "FAST_TRACK" && (candidate.DefectId.HasValue && row.DefectId == candidate.DefectId ||
                candidate.LocalDefectId.HasValue && row.LocalDefectId == candidate.LocalDefectId), ct))
            Deny(409, "incident_state_conflict");

        var proof = await ReadCrewIncidentBeforeEvidenceAsync(task, input.ClientResultId, candidate.DefectId, candidate.LocalDefectId,
            candidate.VerificationTargetId, Decode<Guid[]>(candidate.BeforeIds), input.BeforeLock, now, ct);
        // An explicit invalid signature gets its own error. Legacy metadata can be recorded for investigation.
        if (input.BeforeLock is not null && !proof.BeforeLockProven) Deny(422, "incident_lock_invalid");
        if (!proof.Authenticated || proof.Recoverable) Deny(422, "incident_source_unavailable");
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var anchor = scope.Targets.SingleOrDefault(item => item.PointId == candidate.VerificationTargetId)?.Point ??
            scope.Defects.SingleOrDefault(item => item.DefectId == candidate.DefectId)?.Point;
        if (anchor is null && proof.Point is { } newPoint)
        {
            var route = Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot);
            var centerline = route.Centerline.Select(point => new CrewResultCoordinate(point[1], point[0])).ToArray();
            if (!CrewResultRules.WithinPinnedRoute(new(newPoint.Latitude, newPoint.Longitude, newPoint.AccuracyMeters), centerline))
                Deny(422, "gps_invalid");
            anchor = newPoint;
        }
        var row = new CrewIncidentRow
        {
            Id = Guid.NewGuid(),
            ClientResultId = input.ClientResultId,
            DefectId = candidate.DefectId,
            LocalDefectId = candidate.LocalDefectId,
            VerificationTargetId = candidate.VerificationTargetId,
            DefectCode = candidate.DefectCode,
            State = "OPEN",
            Reason = input.Reason,
            RejectionCode = candidate.RejectionCode,
            BeforeOriginIds = candidate.BeforeIds,
            BeforeLockProven = proof.BeforeLockProven && anchor is not null && proof.Point is not null &&
                CrewResultRules.WithinEvidencePoint(new(proof.Point.Latitude, proof.Point.Longitude, proof.Point.AccuracyMeters),
                    new(anchor.Latitude, anchor.Longitude)),
            SourceIds = JsonSerializer.Serialize(proof.SourceIds, Json),
            Anchor = anchor is null ? null : JsonSerializer.Serialize(anchor, Json),
            Version = 1
        };
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskIncidents (Id, ProjectId, TaskId, AssignmentId, Round, ClientResultId,
                DefectId, LocalDefectId, VerificationTargetId, DefectCode, State, Reason, RejectionCode, BeforeLockProven,
                BeforeOriginIds, SourceIds, Anchor, [Version])
            VALUES ({row.Id}, {task.ProjectId}, {task.Id}, {task.AssignmentId}, {task.Round}, {row.ClientResultId},
                {row.DefectId}, {row.LocalDefectId}, {row.VerificationTargetId}, {row.DefectCode}, {row.State}, {row.Reason},
                {row.RejectionCode}, {row.BeforeLockProven}, {row.BeforeOriginIds}, {row.SourceIds}, {row.Anchor}, {row.Version})
            """, ct);
        await RecordCrewIncidentEventAsync(row, command.ActorId, now,
            new { input.BatchId, input.BeforeCaptureOriginIds, input.BeforeLock, row.BeforeLockProven }, ct);
        return new(201, Value: CrewIncidentView(row, command.Role, true),
            Version: CrewVersionTag(row.Version), ResourceId: row.Id);
    }

    private async Task ConcludeCrewIncidentAsync(CrewTaskRow task, CrewIncidentRow row, Guid actor,
        CrewIncidentConclusion conclusion, DateTimeOffset now, CancellationToken ct)
    {
        if (row.State != "REVIEW_REQUIRED") Deny(409, "incident_state_conflict");
        if (!row.BeforeLockProven || row.ConditionEvidence is null || row.Anchor is null) Deny(409, "incident_evidence_incomplete");
        var reason = IncidentReason(conclusion.Reason);
        if (conclusion.Decision is not ("CONDITION_REPAIRED" or "NEEDS_NORMAL")) Deny(422, "validation_error");
        if (row.LocalDefectId is Guid local)
            row.DefectId = await ResolveLocalDefectAsync(task, local, ct);
        if (conclusion.Decision == "NEEDS_NORMAL")
            await MaterializeIncidentNormalDefectAsync(task, row, actor, conclusion.Severity, reason, now, ct);
        var targets = Decode<CrewTaskScope>(task.WorkScope).Targets;
        var target = targets.SingleOrDefault(t => row.VerificationTargetId == t.PointId);
        if (target?.CaseId is not null)
        {
            var pin = new CrewResultEntryInput(row.ClientResultId, "VERIFICATION", [], null, row.DefectId, row.LocalDefectId,
                row.DefectCode, null, null, target.PointId, "CONFIRMED", reason, null, null, null);
            var evidence = Decode<CrewTaskEvidence[]>(row.ConditionEvidence);
            await RecordFieldResultAsync(task, target, row.Id, pin, evidence.Select(file => file.FileId).ToArray(), ct);
            await RecordFieldReviewAsync(task.ProjectId, row.Id, target.PointId, "ACCEPTED", ct);
        }
        row.State = "CONCLUDED";
        row.Decision = conclusion.Decision;
        await SaveCrewIncidentAsync(task, row, actor, now, new { Reason = reason, conclusion.Decision }, ct);
    }

    private async Task MaterializeIncidentNormalDefectAsync(CrewTaskRow task, CrewIncidentRow row, Guid actor,
        string? severity, string reason, DateTimeOffset now, CancellationToken ct)
    {
        var point = Decode<CrewTaskPoint>(row.Anchor!);
        var route = Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot);
        var chainage = CrewRouteChainage(route, point);
        if (row.DefectId is Guid id)
        {
            var existing = await db.Defects.AsNoTracking().SingleOrDefaultAsync(d => d.ProjectId == task.ProjectId && d.Id == id, ct);
            if (existing is not null)
            {
                if (existing.Status != DefectStatus.Verified ||
                    !route.Sections.Any(s => s.RoadSectionVersionId == existing.RoadSectionVersionId))
                    Deny(409, "result_not_ready");
                return;
            }
            if (row.LocalDefectId is null) Deny(409, "result_not_ready");
        }
        if (!Enum.TryParse<DefectSeverity>(severity, true, out var confirmedSeverity) || !IsCrewReviewSeverity(severity))
            Deny(422, "validation_error");
        var sectionId = route.Sections.Where(s => s.FromM <= chainage && chainage <= s.ToM)
            .OrderBy(s => s.WarrantyEndsAt).ThenBy(s => s.FromM).FirstOrDefault()?.RoadSectionVersionId;
        var section = await db.RoadSectionVersions.AsNoTracking().SingleOrDefaultAsync(v => v.Id == sectionId, ct);
        if (section is null || !await db.DefectTypes.AnyAsync(t => t.Code == row.DefectCode && t.IsActive, ct))
            Deny(409, "result_not_ready");
        var coordinate = Wgs84MetricProjection.Project(point.Longitude, point.Latitude, section.Geometry.SRID);
        if (coordinate is null) Deny(409, "result_not_ready");
        row.DefectId ??= Guid.NewGuid();
        db.Defects.Add(Defect.CreateFromFieldObservation(row.DefectId.Value, task.ProjectId, section.Id, row.DefectCode,
            confirmedSeverity, new Point(coordinate) { SRID = section.Geometry.SRID }, now, DefectStatus.Verified));
        var proof = JsonSerializer.Serialize(new { IncidentId = row.Id, ConditionEvidence = Decode<CrewTaskEvidence[]>(row.ConditionEvidence!) }, Json);
        db.DefectVerificationLogs.Add(DefectVerificationLog.Create(Guid.NewGuid(), row.DefectId.Value, null,
            DefectVerificationAction.Confirm, null, proof, null, null, actor, reason));
        await db.SaveChangesAsync(ct);
    }

    private async Task SaveCrewIncidentAsync(CrewTaskRow task, CrewIncidentRow row, Guid actor, DateTimeOffset now,
        object detail, CancellationToken ct)
    {
        var previous = row.Version++;
        if (await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.CrewTaskIncidents SET DefectId={row.DefectId}, State={row.State}, Decision={row.Decision},
                VerificationAttemptId={row.VerificationAttemptId}, RequestedAt={row.RequestedAt}, ConditionEvidence={row.ConditionEvidence},
                [Version]={row.Version}
            WHERE Id={row.Id} AND TaskId={task.Id} AND AssignmentId={task.AssignmentId} AND Round={task.Round} AND [Version]={previous}
            """, ct) != 1)
            Deny(412, "concurrency_conflict");
        await RecordCrewIncidentEventAsync(row, actor, now, detail, ct);
    }

    private async Task RecordCrewIncidentEventAsync(CrewIncidentRow row, Guid actor, DateTimeOffset now, object detail,
        CancellationToken ct) => await db.Database.ExecuteSqlInterpolatedAsync($"""
        INSERT INTO dbo.CrewTaskIncidentEvents (IncidentId, [Version], ActorId, State, At, Detail)
        VALUES ({row.Id}, {row.Version}, {actor}, {row.State}, {now}, {JsonSerializer.Serialize(detail, Json)})
        """, ct);

    private static string IncidentReason(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason) || reason.Trim().Length > 500) Deny(422, "validation_error");
        return reason.Trim();
    }

}
