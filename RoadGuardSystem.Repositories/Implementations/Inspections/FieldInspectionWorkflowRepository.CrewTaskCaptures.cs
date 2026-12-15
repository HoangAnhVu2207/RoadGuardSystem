using Microsoft.EntityFrameworkCore;
using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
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
            input.OriginId == input.ClientResultId || input.CapturedAt == default || input.Purpose is not ("BEFORE" or "AFTER") ||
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
