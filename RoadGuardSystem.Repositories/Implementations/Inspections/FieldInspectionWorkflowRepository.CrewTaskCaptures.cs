using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed class CrewIncidentCaptureSource
    {
        public Guid Id { get; set; }
        public Guid OriginId { get; set; }
        public Guid CaptureOriginId { get; set; }
        public Guid ClientResultId { get; set; }
        public string ChecksumSha256 { get; set; } = "";
        public string SignedPayloadSha256 { get; set; } = "";
        public double Latitude { get; set; }
        public double Longitude { get; set; }
        public double AccuracyMeters { get; set; }
        public DateTimeOffset CapturedAt { get; set; }
    }

    private sealed record CrewIncidentBeforeEvidence(bool Authenticated, bool BeforeLockProven, Guid[] SourceIds,
        CrewTaskPoint? Point, bool Recoverable = false);
    private sealed record CrewIncidentVerificationEvidence(CrewTaskEvidence[] Evidence, string? Error);

    private async Task<CrewIncidentBeforeEvidence> ReadCrewIncidentBeforeEvidenceAsync(CrewTaskRow task,
        Guid clientResultId, Guid? defectId, Guid? localDefectId, Guid? verificationTargetId, Guid[] captureOriginIds,
        CrewTaskBeforeLockProof? beforeLock, DateTimeOffset now, CancellationToken ct)
    {
        var none = new CrewIncidentBeforeEvidence(false, false, [], null);
        if (!CrewResultRules.IsValidPhotoCount(captureOriginIds.Length) ||
            captureOriginIds.Any(id => id == Guid.Empty) || captureOriginIds.Distinct().Count() != captureOriginIds.Length ||
            task.AssignmentId is not Guid assignmentId || task.CrewId is not Guid crewId ||
            task.DeviceRegistrationId is not Guid registrationId || task.DeviceId is not Guid deviceId ||
            task.SnapshotId is not Guid snapshotId || task.RevisionId is not Guid revisionId ||
            task.TimeAnchorId is not Guid timeAnchorId || !await HasCrewCaptureSchemaAsync(ct))
            return none;

        var device = await CurrentCrewDeviceAsync(task.ProjectId, crewId, deviceId, ct);
        if (device?.Id != registrationId) return none;

        // Sources are committed only after authenticating the v3 envelope and remain immutable.
        // A missing Files row or object must never erase the source declaration or the lock proof.
        var sources = await db.Database.SqlQuery<CrewIncidentCaptureSource>($"""
            SELECT Id, OriginId, CaptureOriginId, ClientResultId, ChecksumSha256, SignedPayloadSha256, CapturedAt, Latitude, Longitude, AccuracyMeters
            FROM dbo.CrewTaskCaptureSources
            WHERE ProjectId={task.ProjectId} AND TaskId={task.Id} AND AssignmentId={assignmentId}
                AND CrewId={crewId} AND DeviceRegistrationId={registrationId} AND DeviceId={deviceId}
                AND SnapshotId={snapshotId} AND RevisionId={revisionId} AND TimeAnchorId={timeAnchorId}
                AND Round={task.Round} AND Purpose='BEFORE'
            """).Where(source => captureOriginIds.Contains(source.CaptureOriginId)).ToArrayAsync(ct);
        if (sources.Length != captureOriginIds.Length ||
            sources.Select(source => source.ChecksumSha256).Distinct(StringComparer.Ordinal).Count() != sources.Length)
            return none;

        var sourceIds = sources.OrderBy(source => source.CaptureOriginId).Select(source => source.Id).ToArray();
        var first = sources.Single(source => source.CaptureOriginId == captureOriginIds[0]);
        var point = new CrewTaskPoint(first.Latitude, first.Longitude, first.AccuracyMeters);
        var serverLock = false;
        if (!sources.All(source => source.ClientResultId == clientResultId))
        {
            // A server-accepted OBSERVATION already sealed its exact BEFORE set. Fast Track can
            // reference that set for the same defect, with a different client-result ID.
            if (defectId is null && localDefectId is null || verificationTargetId is not null ||
                sources.Select(source => source.ClientResultId).Distinct().Count() != 1)
                return none;
            var observationId = sources[0].ClientResultId;
            var observation = await CrewResults(task, task.Round).SingleOrDefaultAsync(row => row.ClientResultId == observationId &&
                row.Kind == "OBSERVATION" && row.VerificationTargetId == null &&
                (localDefectId.HasValue ? row.LocalDefectId == localDefectId : row.DefectId == defectId), ct);
            if (observation is null) return none;
            var provenIds = Decode<JsonElement>(observation.ResultJson).GetProperty("before").EnumerateArray()
                .Select(photo => photo.GetProperty("captureOriginId").GetGuid()).ToHashSet();
            if (!provenIds.SetEquals(captureOriginIds)) return none;
            serverLock = true;
        }

        if (beforeLock is null)
            return new(true, serverLock, sourceIds, point, await HasRecoverableBeforeSetAsync(task, sources, now, ct));
        var scope = new CrewTaskBeforeLockScope(task.ProjectId, task.Id, assignmentId, crewId, registrationId,
            deviceId, snapshotId, revisionId, timeAnchorId, task.Round, clientResultId, defectId, localDefectId,
            verificationTargetId);
        var proven = beforeLock.LockedAt >= sources.Max(source => source.CapturedAt) && beforeLock.LockedAt <= now &&
            VerifyCrewBeforeLock(scope, beforeLock, sources, device.SigningPublicKey);
        return new(true, proven, sourceIds, point, proven && await HasRecoverableBeforeSetAsync(task, sources, now, ct));
    }

    private sealed class CrewIncidentSourceUpload
    {
        public Guid SourceId { get; set; }
        public Guid FileId { get; set; }
    }

    private async Task<bool> HasRecoverableBeforeSetAsync(CrewTaskRow task, CrewIncidentCaptureSource[] sources,
        DateTimeOffset now, CancellationToken ct)
    {
        // A stale fileId can cause M07 to reject a row even while all original uploads are available.
        var sourceIds = sources.Select(source => source.Id).ToArray();
        var uploads = await db.Database.SqlQueryRaw<CrewIncidentSourceUpload>("""
            SELECT a.SourceId, u.FileId FROM dbo.CrewTaskCaptureAdmissions a
            JOIN dbo.CrewTaskCaptureUploads u ON u.AdmissionId=a.Id
            """).Where(upload => sourceIds.Contains(upload.SourceId)).ToArrayAsync(ct);
        var filesBySource = uploads.ToLookup(upload => upload.SourceId, upload => upload.FileId);
        foreach (var source in sources)
        {
            var usable = false;
            foreach (var fileId in filesBySource[source.Id])
            {
                if (await ReadCrewCaptureUploadAsync(task, source.ClientResultId, fileId, now, ct) is null) continue;
                usable = true;
                break;
            }
            if (!usable) return false;
        }
        return true;
    }

    private static bool VerifyCrewBeforeLock(CrewTaskBeforeLockScope scope, CrewTaskBeforeLockProof proof,
        CrewIncidentCaptureSource[] sources, string signingPublicKey)
    {
        try
        {
            CrewTaskBeforeLock.Verify(scope, proof, sources.Select(source =>
                new CrewTaskBeforeLockCapture(source.OriginId, source.CaptureOriginId, source.SignedPayloadSha256)).ToArray(),
                signingPublicKey);
            return true;
        }
        catch (Exception exception) when (exception is CryptographicException or FormatException or ArgumentException)
        {
            return false;
        }
    }

    private async Task<CrewIncidentVerificationEvidence> ReadCrewIncidentVerificationAsync(CrewTaskRow task,
        Guid verificationAttemptId, DateTimeOffset requestedAt, CrewResultPhotoInput[]? photos, CrewTaskPoint anchor,
        DateTimeOffset now, CancellationToken ct)
    {
        if (photos is null || !CrewResultRules.IsValidPhotoCount(photos.Length) ||
            photos.Any(photo => photo is null || photo.FileId == Guid.Empty || photo.CaptureOriginId == Guid.Empty))
            return new([], "photo_set_incomplete");

        var evidence = new List<CrewTaskEvidence>(photos.Length);
        var rules = new List<CrewResultPhoto>(photos.Length);
        var waiting = false;
        var site = new CrewResultCoordinate(anchor.Latitude, anchor.Longitude);
        foreach (var photo in photos)
        {
            var upload = await ReadCrewCaptureUploadAsync(task, verificationAttemptId, photo.FileId, now, ct);
            if (upload is null || upload.Source.Purpose != CrewTaskCaptureDeclaration.CurrentConditionPurpose ||
                upload.Source.CaptureOriginId != photo.CaptureOriginId)
                return new([], "photo_set_incomplete");
            var source = upload.Source;
            if (source.CapturedAt < requestedAt || source.CapturedAt > now ||
                photo.CapturedAt.HasValue && photo.CapturedAt != source.CapturedAt)
                return new([], "validation_error");
            if (source.Latitude is not double lat || source.Longitude is not double lon || source.AccuracyMeters is not double accuracy ||
                photo.Capture is not null && photo.Capture != new CrewResultCaptureInput(lat, lon, accuracy, source.CapturedAt))
                return new([], "gps_invalid");
            var gps = new CrewResultGps(lat, lon, accuracy);
            if (!CrewResultRules.WithinEvidencePoint(gps, site))
                return new([], "gps_invalid");
            rules.Add(new(photo.FileId, source.CaptureOriginId, source.ChecksumSha256, gps));
            evidence.Add(new(photo.FileId, source.OriginId));
            waiting |= upload.AwaitingVerification;
        }

        var error = CrewResultRules.Validate(new("VERIFICATION", rules, [])).ErrorCode;
        if (error is not null || waiting) return new([], error ?? "file_not_ready");
        return new(evidence.ToArray(), null);
    }


    private sealed class CrewCaptureBinding
    {
        public Guid FileId { get; set; }
        public Guid OriginId { get; set; }
        public Guid CaptureOriginId { get; set; }
        public string Purpose { get; set; } = "";
        public string ChecksumSha256 { get; set; } = "";
        public DateTimeOffset CapturedAt { get; set; }
        public double? Latitude { get; set; }
        public double? Longitude { get; set; }
        public double? AccuracyMeters { get; set; }
        public string MediaType { get; set; } = "";
        public long SizeBytes { get; set; }
    }

    private sealed class CrewCaptureAdmissionSource
    {
        public Guid Id { get; set; }
        public Guid? AdmissionId { get; set; }
        public Guid ClientResultId { get; set; }
        public string Purpose { get; set; } = "";
        public string ChecksumSha256 { get; set; } = "";
        public DateTimeOffset CapturedAt { get; set; }
    }

    private async Task GuardCrewCaptureAsync(CrewTaskCommand command, CrewTaskRow task, CancellationToken ct)
    {
        var input = command.Input as CrewTaskCaptureAdmissionInput;
        if (input is null || input.AssignmentId == Guid.Empty || input.DeviceId == Guid.Empty || input.SnapshotId == Guid.Empty ||
            input.RevisionId == Guid.Empty || input.TimeAnchorId == Guid.Empty || input.OriginId == Guid.Empty ||
            input.CaptureOriginId == Guid.Empty || input.ClientResultId == Guid.Empty ||
            input.OriginId == input.ClientResultId || input.CapturedAt == default || input.Purpose is not ("BEFORE" or "AFTER" or CrewTaskCaptureDeclaration.CurrentConditionPurpose) ||
            input.ChecksumSha256 is not { Length: 64 } || input.ChecksumSha256.Any(ch =>
                ch is not (>= 'a' and <= 'f') and not (>= '0' and <= '9')))
            Deny(422, "validation_error");

        if (input.AssignmentId != task.AssignmentId || task.AcceptedAt is null)
            Deny(409, "assignment_revoked");
        if (input.DeviceId != task.DeviceId || input.SnapshotId != task.SnapshotId ||
            input.RevisionId != task.RevisionId || input.TimeAnchorId != task.TimeAnchorId ||
            task.DeviceRegistrationId is null)
            Deny(422, "invalid_origin");
        var registrationId = task.DeviceRegistrationId.Value;

        // A guarded replay uses a shorter transaction than a first write. Hold both ranges
        // through the receipt check so a simultaneous device replacement or revocation cannot pass it.
        await db.Set<OfflineDeviceRegistration>().FromSqlInterpolated($"""
            SELECT * FROM dbo.OfflineDeviceRegistrations WITH (HOLDLOCK)
            WHERE ProjectId={task.ProjectId} AND ActorId={command.ActorId} AND DeviceId={input.DeviceId}
            """).AsNoTracking().LoadAsync(ct);
        await db.Set<OfflineDeviceRevocation>().FromSqlInterpolated($"""
            SELECT * FROM dbo.OfflineDeviceRevocations WITH (HOLDLOCK) WHERE DeviceRegistrationId={registrationId}
            """).AsNoTracking().LoadAsync(ct);
        if ((await CurrentCrewDeviceAsync(task.ProjectId, command.ActorId, input.DeviceId, ct))?.Id != registrationId)
            Deny(422, "invalid_origin");

        if (!await HasCrewCaptureSchemaAsync(ct)) Deny(503, "service_unavailable");

        // Check the original receipt's source against the current round. Payload differences
        // within the same authorized scope are handled by the common idempotency fingerprint.
        var stored = await db.IdempotencyRecords.AsNoTracking()
            .Where(x => x.ProjectId == task.ProjectId && x.ActorUserId == command.ActorId &&
                x.Operation == "rc4.crew-task.CaptureAdmission" && x.IdempotencyKey == command.Key)
            .Select(x => x.OutcomeJson).SingleOrDefaultAsync(ct);
        if (stored is null) return;
        var payload = Decode<CrewTaskPayload>(stored);
        var receipt = payload.Value.Deserialize<CrewTaskCaptureAdmissionResponse>(Json);
        if (receipt is null || receipt.UploadTargetId != task.Id ||
            !await db.Database.SqlQuery<Guid>(CrewCaptureReceiptSource(task, receipt)).AnyAsync(ct))
            Deny(422, "invalid_origin");
    }

    private static FormattableString CrewCaptureReceiptSource(CrewTaskRow task, CrewTaskCaptureAdmissionResponse receipt) => $"""
        SELECT s.Id AS [Value]
        FROM dbo.CrewTaskCaptureSources s
        JOIN dbo.CrewTaskCaptureAdmissions a ON a.SourceId=s.Id
        WHERE a.Id={receipt.AdmissionId} AND s.CaptureOriginId={receipt.CaptureOriginId}
            AND s.ProjectId={task.ProjectId} AND s.TaskId={task.Id}
            AND s.AssignmentId={task.AssignmentId} AND s.CrewId={task.CrewId} AND s.RevisionId={task.RevisionId}
            AND s.DeviceRegistrationId={task.DeviceRegistrationId} AND s.DeviceId={task.DeviceId}
            AND s.SnapshotId={task.SnapshotId} AND s.TimeAnchorId={task.TimeAnchorId} AND s.Round={task.Round}
        """;

    private async Task<CrewTaskResponse> AdmitCrewCaptureAsync(CrewTaskCommand command, CrewTaskRow task,
        DateTimeOffset now, CancellationToken ct)
    {
        var input = (CrewTaskCaptureAdmissionInput)command.Input!;
        var source = await db.Database.SqlQuery<CrewCaptureAdmissionSource>($"""
            SELECT s.Id, a.Id AS AdmissionId, s.ClientResultId, s.Purpose, s.ChecksumSha256, s.CapturedAt
            FROM dbo.CrewTaskCaptureSources s
            LEFT JOIN dbo.CrewTaskCaptureAdmissions a ON a.SourceId=s.Id
            WHERE s.ProjectId={task.ProjectId} AND s.TaskId={task.Id}
                AND s.AssignmentId={task.AssignmentId} AND s.CrewId={task.CrewId} AND s.RevisionId={task.RevisionId}
                AND s.DeviceRegistrationId={task.DeviceRegistrationId} AND s.DeviceId={task.DeviceId}
                AND s.SnapshotId={task.SnapshotId} AND s.TimeAnchorId={task.TimeAnchorId} AND s.Round={task.Round}
                AND s.OriginId={input.OriginId} AND s.CaptureOriginId={input.CaptureOriginId}
            """).SingleOrDefaultAsync(ct);
        if (source is null || source.ClientResultId != input.ClientResultId || source.Purpose != input.Purpose ||
            source.CapturedAt != input.CapturedAt || source.ChecksumSha256 != input.ChecksumSha256)
            Deny(422, "invalid_origin");

        if (source.Purpose == CrewTaskCaptureDeclaration.CurrentConditionPurpose &&
            (!await CrewIncidentCaptureScope.HasSchemaAsync(db, ct) || task.Status != CrewTaskState.Accepted ||
             !await CrewIncidentCaptureScope.IsOpenAttemptAsync(db, task.ProjectId, task.Id, task.AssignmentId,
                 task.Round, source.ClientResultId, source.CapturedAt, ct)))
            Deny(422, "invalid_origin");

        var admissionId = source.AdmissionId;
        if (admissionId is null)
        {
            if (task.Status != CrewTaskState.Accepted || await db.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM dbo.CrewTaskResults
                WHERE ProjectId={task.ProjectId} AND TaskId={task.Id}
                    AND AssignmentId={task.AssignmentId} AND Round={task.Round} AND ClientResultId={input.ClientResultId}
                """).AnyAsync(ct))
                Deny(422, "invalid_origin");

            admissionId = Guid.NewGuid();
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO dbo.CrewTaskCaptureAdmissions (Id, SourceId, AdmittedAt)
                VALUES ({admissionId}, {source.Id}, {now})
                """, ct);
        }

        return new(201, Value: new CrewTaskCaptureAdmissionResponse(admissionId.Value, input.CaptureOriginId, task.Id),
            ResourceId: admissionId.Value);
    }

    private sealed record CrewBoundUpload(CrewCaptureBinding Source, bool AwaitingVerification);

    private async Task<CrewBoundUpload?> ReadCrewCaptureUploadAsync(CrewTaskRow task, Guid clientResultId,
        Guid fileId, DateTimeOffset now, CancellationToken ct)
    {
        var binding = await db.Database.SqlQuery<CrewCaptureBinding>($"""
            SELECT u.FileId, s.OriginId, s.CaptureOriginId, s.Purpose, s.ChecksumSha256,
                s.CapturedAt, s.Latitude, s.Longitude, s.AccuracyMeters, s.MediaType, s.SizeBytes
            FROM dbo.CrewTaskCaptureUploads u
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId
            WHERE u.FileId={fileId} AND s.ClientResultId={clientResultId}
                AND s.ProjectId={task.ProjectId} AND s.TaskId={task.Id}
                AND s.AssignmentId={task.AssignmentId} AND s.CrewId={task.CrewId} AND s.RevisionId={task.RevisionId}
                AND s.DeviceRegistrationId={task.DeviceRegistrationId} AND s.DeviceId={task.DeviceId}
                AND s.SnapshotId={task.SnapshotId} AND s.TimeAnchorId={task.TimeAnchorId} AND s.Round={task.Round}
            """).SingleOrDefaultAsync(ct);
        if (binding is null) return null;

        var matches = await (from file in db.Files.AsNoTracking()
                             join scope in db.FileScopes.AsNoTracking() on file.Id equals scope.FileId
                             join session in db.UploadSessions.AsNoTracking() on file.Id equals session.FileId
                             where file.Id == fileId && file.UploadedByUserId == task.CrewId &&
                                 scope.ProjectId == task.ProjectId && scope.TargetId == task.Id &&
                                 scope.OwnerUserId == task.CrewId && session.OwnerUserId == task.CrewId &&
                                 session.SupersededByUploadId == null
                             select new { File = file, Scope = scope, Session = session }).Take(2).ToArrayAsync(ct);
        if (matches.Length != 1) return null;
        var match = matches[0];
        if (!match.Session.HasOwnedMultipartKey() || match.File.StorageUri != $"uploads/{fileId:N}" ||
            match.File.Checksum != binding.ChecksumSha256 || match.Session.ExpectedChecksumSha256 != binding.ChecksumSha256 ||
            match.File.MimeType != binding.MediaType || match.Session.MediaType != binding.MediaType ||
            match.File.SizeBytes != binding.SizeBytes || match.Session.ExpectedSizeBytes != binding.SizeBytes ||
            match.Scope.Purpose != binding.Purpose || match.Session.Purpose != binding.Purpose)
            return null;

        return match.Session.Status switch
        {
            UploadSessionStatus.Verified => new(binding, false),
            UploadSessionStatus.Verifying => new(binding, true),
            UploadSessionStatus.Pending or UploadSessionStatus.Uploading when match.Session.ExpiresAt > now => new(binding, true),
            _ => null
        };
    }

    private async Task<bool> HasCrewCaptureSchemaAsync(CancellationToken ct) =>
        await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureAdmissions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureUploads', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL THEN 1 ELSE 0 END AS [Value]
            """).SingleAsync(ct) == 1;
}
