using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewSyncedRow
    {
        public Guid Id { get; set; }
        public Guid ClientResultId { get; set; }
        public Guid? DefectId { get; set; }
        public Guid? LocalDefectId { get; set; }
        public Guid? VerificationTargetId { get; set; }
        public string PayloadHash { get; set; } = "";
        public string Kind { get; set; } = "";
        public string ResultJson { get; set; } = "";
    }

    private sealed class CrewBatchRow
    {
        public Guid BatchId { get; set; }
        public string PayloadHash { get; set; } = "";
        public string Outcome { get; set; } = "";
    }

    private sealed record CrewBatchView(Guid BatchId, CrewResultReceipt[] Receipts, bool NormalReviewReady, bool RouteReleased);
    private sealed record CrewResolvedPhoto(Guid FileId, Guid CaptureOriginId, DateTimeOffset CapturedAt,
        string Checksum, CrewResultCaptureInput? Capture, Guid OriginId, bool AwaitingVerification)
    {
        public CrewResultPhoto ForRules() => new(FileId, CaptureOriginId, Checksum, Capture is null ? null :
            new(Capture.Latitude, Capture.Longitude, Capture.AccuracyMeters));
    }

    private async Task GuardCrewResultBatchAsync(CrewTaskRow task, CrewResultBatchInput input, CancellationToken ct)
    {
        await RequireCrewResultSchemaAsync(ct);
        if (task.AcceptedAt is null || input.DeviceId != task.DeviceId || input.SnapshotId != task.SnapshotId ||
            input.TimeAnchorId != task.TimeAnchorId ||
            (await CurrentCrewDeviceAsync(task.ProjectId, task.CrewId!.Value, input.DeviceId, ct))?.Id != task.DeviceRegistrationId)
            Deny(409, "assignment_revoked");
        if (input.RevisionId != task.RevisionId) Deny(409, "policy_mismatch");
    }

    private async Task<CrewTaskResponse> SubmitCrewResultBatchAsync(CrewTaskRow task, CrewResultBatchInput input,
        DateTimeOffset now, CancellationToken ct)
    {
        if (input.BatchId == Guid.Empty || input.Entries is not { Length: >= 1 and <= 100 })
            Deny(422, "validation_error");

        var ids = input.Entries.Select(ClientResultId).ToArray();
        if (ids.Any(id => id == Guid.Empty) || ids.Distinct().Count() != ids.Length) Deny(422, "validation_error");
        var fingerprint = Hash(input);
        var previous = await CrewBatches(task, task.Round).SingleOrDefaultAsync(b => b.BatchId == input.BatchId, ct);
        if (previous is not null)
        {
            if (previous.PayloadHash != fingerprint) Deny(409, "idempotency_conflict");
            return new(200, Value: Decode<CrewBatchView>(previous.Outcome), ResourceId: task.Id);
        }

        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var route = Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot);
        var centerline = route.Centerline.Select(p => new CrewResultCoordinate(p[1], p[0])).ToArray();
        var policy = await ProjectFastTrackPolicyPins.ReadAsync(db, task.ProjectId, task.Id, ct);
        if (policy is null || policy.RevisionId != input.RevisionId) Deny(409, "policy_mismatch");
        var normalRound = await ReadCrewNormalRoundAsync(task, task.Round, ct);

        var receiptsForBatch = new CrewResultReceipt[input.Entries.Length];
        for (var index = 0; index < ids.Length; index++)
        {
            var id = ids[index];
            var content = input.Entries[index];
            var entryHash = Hash(content);
            var existing = await CrewResults(task, task.Round).SingleOrDefaultAsync(row => row.ClientResultId == id, ct);
            if (existing is not null)
            {
                receiptsForBatch[index] = existing.PayloadHash == entryHash
                    ? ExistingCrewReceipt(existing)
                    : new(id, null, null, "REJECTED", "idempotency_conflict", existing.LocalDefectId);
                continue;
            }

            if (task.Status != CrewTaskState.Accepted) Deny(409, "photo_set_locked");

            CrewResultEntryInput? entry;
            try { entry = content.Deserialize<CrewResultEntryInput>(Json); }
            catch (JsonException exception) when (scope.MeasurementRules is not null && MeasurementFormatIssue(exception.Path) is { } issue)
            {
                receiptsForBatch[index] = new(id, null, null, "REJECTED", "validation_error", null,
                    Issues: [issue], RecoveryAction: "REBUILD");
                continue;
            }
            catch (JsonException) { entry = null; }
            var incident = await MatchCrewIncidentAsync(task, entry, ct);
            if (incident is not null && !IsOriginalCrewIncidentResult(incident, entry!))
            {
                receiptsForBatch[index] = new(id, null, null, "REJECTED", "photo_set_locked", entry!.LocalDefectId);
                continue;
            }
            receiptsForBatch[index] = entry is null ? new(id, null, null, "REJECTED", "validation_error", null) :
                await AcceptCrewResultAsync(task, scope, route, centerline, policy, normalRound, entry, content, entryHash, now, ct);
            var receipt = receiptsForBatch[index];
            if (incident is not null && receipt.Status == "ACCEPTED")
                await RecoverCrewIncidentAsync(task, incident, receipt, now, ct);
            await RecordCrewIncidentCandidateAsync(task, input.BatchId, entry, receipt, ct);
        }

        var outcome = new CrewBatchView(input.BatchId, receiptsForBatch, task.Status == CrewTaskState.Submitted,
            task.Status == CrewTaskState.Completed);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskResultBatches (TaskId,AssignmentId,Round,BatchId,PayloadHash,Outcome)
            VALUES ({task.Id},{task.AssignmentId},{task.Round},{input.BatchId},{fingerprint},{JsonSerializer.Serialize(outcome, Json)})
            """, ct);
        return new(200, Value: outcome, ResourceId: task.Id);
    }

    private async Task<CrewResultReceipt> AcceptCrewResultAsync(CrewTaskRow task, CrewTaskScope scope, CrewTaskRouteSnapshot route,
        CrewResultCoordinate[] centerline, ProjectFastTrackPolicyRevision policy, CrewNormalRound? normalRound,
        CrewResultEntryInput entry, JsonElement content, string entryHash, DateTimeOffset now, CancellationToken ct)
    {
        CrewResultReceipt Reject(string code, string status = "REJECTED", CrewResultIssue[]? issues = null,
            string? recovery = null) =>
            new(entry.ClientResultId, null, null, status, code, entry.LocalDefectId, Issues: issues, RecoveryAction: recovery);

        var hasMeasurementRules = scope.MeasurementRules is not null;
        var normal = entry.Kind == "NORMAL";
        var fast = entry.Kind == "FAST_TRACK";
        var verification = entry.Kind == "VERIFICATION" || fast && entry.VerificationTargetId.HasValue;
        var packageVerification = normalRound is not null && entry.Kind == "VERIFICATION";
        var roundItem = normalRound?.Items.SingleOrDefault(item =>
            item.Kind == entry.Kind && (normal && item.DefectId == entry.DefectId ||
            packageVerification && item.PointId == entry.VerificationTargetId));
        var defect = scope.Defects.SingleOrDefault(d => d.DefectId == (roundItem?.DefectId ?? entry.DefectId));
        var target = scope.Targets.SingleOrDefault(t => t.PointId == entry.VerificationTargetId);
        if (packageVerification && roundItem?.PointId is Guid targetId && defect is not null)
            target = new(targetId, roundItem.SourceResultId, defect.Point, null, null);
        var isNew = defect is null && target is null && !verification;
        var shapeValid = entry.Kind switch
        {
            "OBSERVATION" => target is null && !entry.VerificationTargetId.HasValue && entry.Round is null,
            "VERIFICATION" when packageVerification => target is not null && roundItem is not null &&
                entry.Round == task.Round && (!entry.DefectId.HasValue || entry.DefectId == roundItem.DefectId) &&
                !entry.LocalDefectId.HasValue && entry.Outcome is null && entry.Measurements is null &&
                entry.Code is null && !entry.PerformedAt.HasValue && !entry.FinishedAt.HasValue,
            "VERIFICATION" => task.Kind == "FIELD" && target is not null && entry.Outcome is "CONFIRMED" or "NO_DEFECT" or "INSUFFICIENT",
            "FAST_TRACK" => (task.Kind != "NORMAL" || isNew) && (!verification || target is not null) &&
                entry.Code is not null && (hasMeasurementRules || entry.Measurements is not null) && entry.PerformedAt.HasValue && entry.FinishedAt.HasValue,
            "NORMAL" => task.Kind == "NORMAL" && defect is not null && entry.Round == task.Round &&
                (normalRound is null || roundItem is not null) &&
                !entry.LocalDefectId.HasValue && !entry.VerificationTargetId.HasValue && entry.PerformedAt.HasValue && entry.FinishedAt.HasValue,
            _ => false
        };
        if (!shapeValid || entry.DefectId == Guid.Empty || entry.LocalDefectId == Guid.Empty ||
            entry.DefectId.HasValue && (defect is null || entry.LocalDefectId.HasValue) ||
            isNew && !entry.LocalDefectId.HasValue || entry.Note is { Length: > 1000 } ||
            entry.Code is not null && !FixedDefectCatalog.Contains(entry.Code) ||
            !normal && !verification && entry.Code is null)
            return Reject("validation_error");
        if (roundItem?.ResultId is not null ||
            fast && await IsFastTrackMovedToNormalAsync(task, entry, ct) ||
            normal && await CrewResults(task, task.Round).AnyAsync(row => row.Kind == "NORMAL" && row.DefectId == entry.DefectId, ct) ||
            target is not null && await CrewResults(task, task.Round).AnyAsync(row => row.VerificationTargetId == target.PointId, ct))
            return Reject("photo_set_locked");

        var measurements = entry.Measurements;
        var code = entry.Code ?? defect?.Code;
        if (hasMeasurementRules && (fast || normal || entry.Kind == "OBSERVATION"))
        {
            if (defect is not null && code != defect.Code)
                return Reject("validation_error", issues: [new("defect", "code", "type_mismatch")], recovery: "REBUILD");
            if (code == "REPAIR_PATCH" && (fast || normal) ||
                fast && (code is "OBLIQUE_CRACK" or "ALLIGATOR_CRACK" || entry.Outcome == "NO_DEFECT"))
                return Reject("validation_error", issues: [new("result", "kind", "not_allowed")]);

            // An approved repair already has a measurement. Validate any resubmitted values.
            var needsMeasurement = !normal || measurements is not null;
            if (needsMeasurement && (entry.Kind != "OBSERVATION" || entry.Outcome != "NO_DEFECT"))
            {
                var rule = scope.MeasurementRules!.SingleOrDefault(rule => rule.Code == code);
                if (rule is null)
                    return Reject("validation_error", issues: [new("measurements", "ruleVersion", "unsupported")]);

                var formatIssue = ValidateCrewMeasurementWireFormat(rule, content);
                if (formatIssue is not null)
                    return Reject("validation_error", issues: [formatIssue], recovery: "REBUILD");
                var validation = CrewMeasurementRules.Validate(rule, measurements);
                if (validation.Issues.Length != 0)
                    return Reject("validation_error", issues: validation.Issues, recovery: "REBUILD");
                measurements = validation.Measurements;
            }
            else
            {
                measurements = null;
            }
        }

        var afterInput = entry.After ?? [];
        if (entry.Before is null || !CrewResultRules.IsValidPhotoCount(entry.Before.Length) ||
            ((normal || fast) ? !CrewResultRules.IsValidPhotoCount(afterInput.Length) : afterInput.Length != 0) ||
            entry.Before.Concat(afterInput).Any(photo => photo is null || photo.FileId == Guid.Empty || photo.CaptureOriginId == Guid.Empty))
            return Reject("photo_set_incomplete");
        if (!await HasCrewCaptureSchemaAsync(ct)) Deny(503, "service_unavailable");
        var (before, beforeError) = await ResolveCrewPhotosAsync(task, entry, entry.Before, "BEFORE", now, ct);
        if (beforeError is not null)
            return Reject(beforeError, recovery: fast && beforeError == "photo_set_incomplete" ? "CHECK_BEFORE_SOURCE" : null);
        var (after, afterError) = await ResolveCrewPhotosAsync(task, entry, afterInput, "AFTER", now, ct);
        if (afterError is not null) return Reject(afterError);
        var lastBefore = before.Max(photo => photo.CapturedAt);
        if (after.Length != 0 && lastBefore > after.Min(photo => photo.CapturedAt))
            return Reject("photo_set_incomplete");

        var point = entry.Point;
        if (point is not null && !before.Any(photo => photo.Capture == point))
            return Reject("gps_invalid");
        var measuredPoint = point ?? before.FirstOrDefault()?.Capture;
        var gps = measuredPoint is null ? null : new CrewResultGps(measuredPoint.Latitude, measuredPoint.Longitude, measuredPoint.AccuracyMeters);
        CrewResultFastTrack? fastTrack = null;
        if (fast)
        {
            // For Fast Track the last verified capture of each phase defines the row's operational timestamps.
            var lastAfter = after.Max(photo => photo.CapturedAt);
            if (entry.PerformedAt != lastBefore || entry.FinishedAt != lastAfter) return Reject("validation_error");

            if (measuredPoint is null) return Reject("gps_invalid");
            var warrantyEnd = CrewSectionWarranty(route, measuredPoint, defect, target);
            if (warrantyEnd is null) return Reject("gps_invalid");
            var startBefore = new[] { task.EndsAt, warrantyEnd.Value, policy.ValidUntil ?? DateTimeOffset.MaxValue }.Min();
            fastTrack = new(policy, task.RevisionId!.Value, entry.Code!, measurements!, lastBefore, startBefore);
        }
        else if (normal && (entry.PerformedAt < lastBefore || entry.PerformedAt > after.Min(photo => photo.CapturedAt) ||
            entry.FinishedAt < entry.PerformedAt || entry.FinishedAt > after.Max(photo => photo.CapturedAt)))
        {
            return Reject("validation_error");
        }

        var result = CrewResultRules.Validate(new(entry.Kind, before.Select(p => p.ForRules()).ToArray(),
            after.Select(p => p.ForRules()).ToArray(), gps, isNew, centerline,
            normal ? new(defect!.Point.Latitude, defect.Point.Longitude) : null, fastTrack));
        if (result.ErrorCode is not null) return Reject(result.ErrorCode);
        // A pending upload must not hide permanent errors elsewhere in this row.
        if (before.Concat(after).Any(photo => photo.AwaitingVerification))
            return Reject("file_not_ready", "RETRY", recovery: hasMeasurementRules ? "RETRY" : null);

        var resultId = Guid.NewGuid();
        var defectId = defect?.DefectId;
        if (entry.LocalDefectId is Guid local && entry.Outcome is not ("NO_DEFECT" or "INSUFFICIENT"))
            defectId = await ResolveLocalDefectAsync(task, local, ct);

        var pointId = target?.PointId ?? (measuredPoint is null ? null : (Guid?)Guid.NewGuid());
        var timing = CrewTiming(task.EndsAt, null, now);
        if (result.FastTrackEvaluation?.VolumeM3 is { } volume && measurements is not null)
            measurements = measurements with { VolumeM3 = volume };
        var resultJson = JsonSerializer.Serialize(new
        {
            Code = code,
            Measurements = measurements,
            Point = measuredPoint,
            Before = before.Select(p =>
                new { p.FileId, p.CaptureOriginId, p.Capture }),
            After = after.Select(p => new { p.FileId, p.CaptureOriginId, p.CapturedAt }),
            EvidenceRefs = before.Concat(after).Select(p => new CrewTaskEvidence(p.FileId, p.OriginId)),
            Timing = timing,
            entry.Outcome,
            entry.Note,
            result.NormalWarnings
        }, Json);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskResults (Id,ProjectId,TaskId,AssignmentId,Round,ClientResultId,PayloadHash,DefectId,
                LocalDefectId,VerificationTargetId,Kind,PointId,ResultJson,State,ReceivedAt)
            VALUES ({resultId},{task.ProjectId},{task.Id},{task.AssignmentId},{task.Round},{entry.ClientResultId},{entryHash},
                {defectId},{entry.LocalDefectId},{target?.PointId},{entry.Kind},{pointId},{resultJson},'PENDING_PM',{now})
            """, ct);
        if (roundItem is not null && await db.Database.ExecuteSqlInterpolatedAsync($"""
            UPDATE dbo.NormalRepairRoundItems SET ResultId={resultId}
            WHERE TaskId={task.Id} AND Round={task.Round} AND DefectId={roundItem.DefectId}
                AND Kind={roundItem.Kind} AND ResultId IS NULL AND Decision IS NULL
            """, ct) != 1)
            Deny(409, "photo_set_locked");
        if (target?.CaseId is not null)
            await RecordFieldResultAsync(task, target, resultId, entry, before.Concat(after).Select(p => p.FileId).ToArray(), ct);
        return new(entry.ClientResultId, resultId, defectId, "ACCEPTED", null, entry.LocalDefectId, timing);
    }

    private static CrewResultIssue? MeasurementFormatIssue(string? path)
    {
        const string prefix = "$.measurements";
        if (string.Equals(path, prefix, StringComparison.OrdinalIgnoreCase))
            return new("measurements", "measurements", "invalid_format");
        if (path?.StartsWith(prefix + ".", StringComparison.OrdinalIgnoreCase) != true)
            return null;

        var field = path[(prefix.Length + 1)..].Split('.')[0];
        return new("measurements", JsonNamingPolicy.CamelCase.ConvertName(field), "invalid_format");
    }

    private static CrewResultIssue? ValidateCrewMeasurementWireFormat(CrewMeasurementRule rule, JsonElement content)
    {
        // Legacy assignments may deserialize integer strings. Versioned forms require integer millimetres as JSON numbers.
        var measurements = content.EnumerateObject().LastOrDefault(property =>
            property.NameEquals("measurements") || string.Equals(property.Name, "measurements", StringComparison.OrdinalIgnoreCase));
        if (measurements.Value.ValueKind != JsonValueKind.Object) return null;

        foreach (var property in measurements.Value.EnumerateObject())
        {
            var field = rule.RequiredFields.FirstOrDefault(field =>
                field is "lengthMm" or "widthMm" or "depthMm" &&
                string.Equals(field, property.Name, StringComparison.OrdinalIgnoreCase));
            if (field is not null && property.Value.ValueKind is not (JsonValueKind.Number or JsonValueKind.Null))
                return new("measurements", field, "invalid_format");
        }
        return null;
    }

    private async Task<(CrewResolvedPhoto[] Photos, string? Error)> ResolveCrewPhotosAsync(CrewTaskRow task, CrewResultEntryInput entry,
        CrewResultPhotoInput[] photos, string purpose, DateTimeOffset now, CancellationToken ct)
    {
        var resolved = new List<CrewResolvedPhoto>(photos.Length);
        foreach (var photo in photos)
        {
            var upload = await ReadCrewCaptureUploadAsync(task, entry.ClientResultId, photo.FileId, now, ct);
            if (upload is null && purpose == "BEFORE" && entry.Kind is ("FAST_TRACK" or "NORMAL") &&
                (entry.LocalDefectId.HasValue || entry.DefectId.HasValue))
            {
                var measured = await CrewResults(task, task.Round).Where(row => row.Kind == "OBSERVATION" &&
                    (entry.LocalDefectId.HasValue && row.LocalDefectId == entry.LocalDefectId ||
                     entry.DefectId.HasValue && row.DefectId == entry.DefectId)).Take(2).ToArrayAsync(ct);
                if (measured.Length == 1 && Decode<JsonElement>(measured[0].ResultJson).GetProperty("before").EnumerateArray()
                    .Any(evidence => evidence.GetProperty("fileId").GetGuid() == photo.FileId &&
                        evidence.GetProperty("captureOriginId").GetGuid() == photo.CaptureOriginId))
                    upload = await ReadCrewCaptureUploadAsync(task, measured[0].ClientResultId, photo.FileId, now, ct);
            }
            if (upload is null || upload.Source.Purpose != purpose || upload.Source.CaptureOriginId != photo.CaptureOriginId)
                return ([], "photo_set_incomplete");
            var binding = upload.Source;
            if (binding.CapturedAt < task.AcceptedAt || binding.CapturedAt > now ||
                photo.CapturedAt.HasValue && photo.CapturedAt != binding.CapturedAt ||
                photo.Capture is not null && photo.Capture.CapturedAt != binding.CapturedAt)
                return ([], "validation_error");
            var capture = binding.Latitude is double lat && binding.Longitude is double lon && binding.AccuracyMeters is double accuracy
                ? new CrewResultCaptureInput(lat, lon, accuracy, binding.CapturedAt) : null;
            if (photo.Capture is not null && photo.Capture != capture ||
                entry.Kind == "FAST_TRACK" && purpose == "AFTER" && capture is not null)
                return ([], "gps_invalid");
            resolved.Add(new(photo.FileId, binding.CaptureOriginId, binding.CapturedAt, binding.ChecksumSha256,
                capture, binding.OriginId, upload.AwaitingVerification));
        }
        return (resolved.ToArray(), null);
    }

    private static DateTimeOffset? CrewSectionWarranty(CrewTaskRouteSnapshot route, CrewResultCaptureInput point,
        CrewTaskDefect? defect, CrewTaskTarget? target)
    {
        // Chainage uses the pinned WGS84 centerline in travelled order. Co-located sections share the earlier cutoff.
        var anchor = target?.Point ?? defect?.Point ?? new(point.Latitude, point.Longitude, point.AccuracyMeters);
        var chainage = CrewRouteChainage(route, anchor);
        return route.Sections.Where(section => section.FromM <= chainage && chainage <= section.ToM)
            .Select(section => (DateTimeOffset?)section.WarrantyEndsAt).Min();
    }

    private static double? CrewRouteChainage(CrewTaskRouteSnapshot route, CrewTaskPoint anchor)
    {
        var latitudeScale = Math.PI * 6_371_008.8 / 180d;
        var longitudeScale = latitudeScale * Math.Cos(anchor.Latitude * Math.PI / 180d);
        var chainage = 0d;
        var closest = double.PositiveInfinity;
        var matchingM = 0d;
        for (var index = 1; index < route.Centerline.Length; index++)
        {
            var a = route.Centerline[index - 1];
            var b = route.Centerline[index];
            var ax = (a[0] - anchor.Longitude) * longitudeScale;
            var ay = (a[1] - anchor.Latitude) * latitudeScale;
            var dx = (b[0] - a[0]) * longitudeScale;
            var dy = (b[1] - a[1]) * latitudeScale;
            var squaredLength = dx * dx + dy * dy;
            if (squaredLength == 0) continue;
            var fraction = Math.Clamp(-(ax * dx + ay * dy) / squaredLength, 0, 1);
            var x = ax + fraction * dx;
            var y = ay + fraction * dy;
            var squareDistance = x * x + y * y;
            var length = Math.Sqrt(squaredLength);
            if (squareDistance < closest)
            {
                closest = squareDistance;
                matchingM = chainage + fraction * length;
            }
            chainage += length;
        }

        return closest > 60 * 60 ? null : matchingM;
    }

    private async Task<bool> IsFastTrackMovedToNormalAsync(CrewTaskRow task, CrewResultEntryInput entry, CancellationToken ct)
    {
        if (!entry.DefectId.HasValue && !entry.LocalDefectId.HasValue) return false;
        return await db.Database.SqlQuery<Guid?>($"""
            SELECT r.DefectId AS [Value] FROM dbo.CrewTaskResults r
            WHERE r.ProjectId={task.ProjectId} AND r.Kind='FAST_TRACK' AND r.State='TO_NORMAL' AND
                (r.DefectId={entry.DefectId} OR EXISTS (
                    SELECT 1 FROM dbo.CrewTaskLocalDefects l
                    WHERE l.TaskId={task.Id} AND l.AssignmentId={task.AssignmentId} AND l.LocalDefectId={entry.LocalDefectId}
                        AND l.DefectId=r.DefectId))
            """).AnyAsync(ct);
    }

    private async Task<Guid> ResolveLocalDefectAsync(CrewTaskRow task, Guid local, CancellationToken ct)
    {
        var existing = await db.Database.SqlQuery<Guid?>($"""
            SELECT DefectId AS [Value] FROM dbo.CrewTaskLocalDefects
            WHERE TaskId={task.Id} AND AssignmentId={task.AssignmentId} AND LocalDefectId={local}
            """).SingleOrDefaultAsync(ct);
        if (existing.HasValue) return existing.Value;
        var defect = Guid.NewGuid();
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO dbo.CrewTaskLocalDefects (TaskId,AssignmentId,LocalDefectId,DefectId)
            VALUES ({task.Id},{task.AssignmentId},{local},{defect})
            """, ct);
        return defect;
    }

    private IQueryable<CrewSyncedRow> CrewResults(CrewTaskRow task, int round) =>
        db.Database.SqlQuery<CrewSyncedRow>($"""
            SELECT Id,ClientResultId,DefectId,LocalDefectId,VerificationTargetId,PayloadHash,Kind,ResultJson
            FROM dbo.CrewTaskResults WHERE ProjectId={task.ProjectId} AND TaskId={task.Id} AND AssignmentId={task.AssignmentId} AND Round={round}
            """);

    private IQueryable<CrewBatchRow> CrewBatches(CrewTaskRow task, int round) =>
        db.Database.SqlQuery<CrewBatchRow>($"""
            SELECT BatchId,PayloadHash,Outcome FROM dbo.CrewTaskResultBatches
            WHERE TaskId={task.Id} AND AssignmentId={task.AssignmentId} AND Round={round}
            """);

    private static Guid ClientResultId(JsonElement row) =>
        row.ValueKind == JsonValueKind.Object && row.TryGetProperty("clientResultId", out var id) &&
        id.ValueKind == JsonValueKind.String && id.TryGetGuid(out var value) ? value : Guid.Empty;

    private static CrewResultReceipt ExistingCrewReceipt(CrewSyncedRow row) => new(row.ClientResultId, row.Id, row.DefectId,
        "ACCEPTED", null, row.LocalDefectId, Decode<JsonElement>(row.ResultJson).GetProperty("timing").Deserialize<CrewResultTiming>(Json));

    private static CrewResultTiming CrewTiming(DateTimeOffset due, DateTimeOffset? finished, DateTimeOffset received, string? reason = null) =>
        new(due, finished, received, finished is null ? null : finished > due, received > due, reason);

    private async Task<bool> HasCrewResultSchemaAsync(CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NULL THEN 0 ELSE 1 END AS [Value]
            """).SingleAsync(ct) == 1;

    private async Task RequireCrewResultSchemaAsync(CancellationToken ct)
    {
        if (!await HasCrewResultSchemaAsync(ct)) Deny(503, "service_unavailable");
    }
}
