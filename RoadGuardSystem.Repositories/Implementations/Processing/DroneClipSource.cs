using System.Data;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Implementations.Inspections;

namespace RoadGuardSystem.Repositories.Implementations.Processing;

public sealed record DroneClipWork(Guid ClipId, Guid MissionId, Guid ProjectId, Guid LegId, int Generation,
    Guid VideoFileId, string VideoSha256, Guid? TelemetryFileId, string? TelemetrySha256, Guid LeaseId, int Attempts);

public sealed record DroneClipFile(Guid Id, string ObjectKey, long Bytes, string Sha256);

public sealed record DroneClipInputSource(string Snapshot, DroneClipFile Video, DroneClipFile? Telemetry);

public sealed record DroneClipGpsResult(string State, string? Reason, IReadOnlyList<DroneInterval> Flown);

/// <summary>Durable input and output for the GPS lane of one mission clip generation.</summary>
public sealed class DroneClipSource(RoadGuardDbContext db)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private const int MaxAttempts = 3;

    private sealed record Pending(Guid ClipId, Guid MissionId, Guid ProjectId, Guid OperatorId, Guid LegId, int Generation,
        Guid VideoFileId, string VideoSha256, Guid? TelemetryFileId, string? TelemetrySha256, int Attempts, string Snapshot);

    public async Task<DroneClipWork?> ClaimAsync(DateTimeOffset now, TimeSpan leaseDuration, CancellationToken ct)
    {
        if (!await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN COL_LENGTH(N'dbo.DroneMissionClips', N'LeaseId') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(ct))
            return null;

        var today = VietnamBusinessDate.From(now);
        var pending = await db.Database.SqlQuery<Pending>($"""
            SELECT TOP (16) c.Id AS ClipId, c.MissionId, m.ProjectId, m.OperatorId, c.LegId, c.Generation,
                c.VideoFileId, c.VideoSha256, c.TelemetryFileId, c.TelemetrySha256, c.Attempts, m.Snapshot
            FROM dbo.DroneMissionClips c JOIN dbo.DroneMissions m ON m.Id=c.MissionId
            WHERE m.State=N'ACCEPTED' AND c.IsCurrent=1 AND c.State IN (N'VALIDATING',N'SYSTEM_RETRY')
                AND (c.NextAttemptAt IS NULL OR c.NextAttemptAt<={now})
                AND (c.LeaseExpiresAt IS NULL OR c.LeaseExpiresAt<={now})
                AND EXISTS (SELECT 1 FROM dbo.ProjectMembers pm WHERE pm.ProjectId=m.ProjectId AND pm.UserId=m.OperatorId
                    AND pm.RoleCode={UserRoleCode.DroneOperator.ToDbCode()} AND pm.Status={(byte)ProjectMemberStatus.Active}
                    AND pm.ValidFrom<={today} AND (pm.ValidTo IS NULL OR pm.ValidTo>={today}))
                AND EXISTS (SELECT 1 FROM dbo.Users op JOIN dbo.Roles role ON op.RoleCode=role.Code
                    WHERE op.Id=m.OperatorId AND op.RoleCode={UserRoleCodeExtensions.DroneOperatorDbCode}
                    AND op.Status={(byte)UserStatus.Active} AND op.MustChangePassword=0 AND role.IsActive=1)
            ORDER BY c.CreatedAt, c.Id
            """).ToArrayAsync(ct);

        foreach (var candidate in pending)
        {
            if (!await CanProcessAsync(candidate, now, ct)) continue;
            var lease = Guid.NewGuid();
            var expires = now + leaseDuration;
            // Keep the lease ID across a SQL execution-strategy retry after an unacknowledged update.
            var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneMissionClips
                SET LeaseId={lease}, LeaseExpiresAt={expires}, Attempts={candidate.Attempts + 1}
                WHERE Id={candidate.ClipId} AND MissionId={candidate.MissionId} AND LegId={candidate.LegId}
                    AND Generation={candidate.Generation} AND IsCurrent=1
                    AND State IN (N'VALIDATING',N'SYSTEM_RETRY')
                    AND ((Attempts={candidate.Attempts} AND (LeaseExpiresAt IS NULL OR LeaseExpiresAt<={now})
                        AND (NextAttemptAt IS NULL OR NextAttemptAt<={now})) OR LeaseId={lease})
                """, ct);
            if (affected == 1)
                return new(candidate.ClipId, candidate.MissionId, candidate.ProjectId, candidate.LegId, candidate.Generation,
                    candidate.VideoFileId, candidate.VideoSha256, candidate.TelemetryFileId, candidate.TelemetrySha256,
                    lease, candidate.Attempts + 1);
        }

        return null;
    }

    public async Task<DroneClipInputSource?> SourceAsync(DroneClipWork work, DateTimeOffset now, CancellationToken ct)
    {
        var pin = await db.Database.SqlQuery<Pending>($"""
            SELECT c.Id AS ClipId, c.MissionId, m.ProjectId, m.OperatorId, c.LegId, c.Generation,
                c.VideoFileId, c.VideoSha256, c.TelemetryFileId, c.TelemetrySha256, c.Attempts, m.Snapshot
            FROM dbo.DroneMissionClips c JOIN dbo.DroneMissions m ON m.Id=c.MissionId
            WHERE m.State=N'ACCEPTED' AND c.IsCurrent=1 AND c.State IN (N'VALIDATING',N'SYSTEM_RETRY')
                AND c.Id={work.ClipId} AND c.MissionId={work.MissionId} AND m.ProjectId={work.ProjectId}
                AND c.LegId={work.LegId} AND c.Generation={work.Generation}
                AND c.LeaseId={work.LeaseId} AND c.LeaseExpiresAt>{now} AND c.Attempts={work.Attempts}
            """).SingleOrDefaultAsync(ct);
        if (pin is null || pin.VideoFileId != work.VideoFileId || pin.VideoSha256 != work.VideoSha256 ||
            pin.TelemetryFileId != work.TelemetryFileId || pin.TelemetrySha256 != work.TelemetrySha256 ||
            !await CanProcessAsync(pin, now, ct))
            return null;

        var video = await ReadFileAsync(pin, work.VideoFileId, work.VideoSha256, "SURVEY_VIDEO", "video/mp4",
            UploadAdmissionPolicy.VideoMaxBytes, ct);
        if (video is null) return null;
        if (work.TelemetryFileId is not Guid id)
            return work.TelemetrySha256 is null ? new(pin.Snapshot, video, null) : null;

        var telemetry = await ReadFileAsync(pin, id, work.TelemetrySha256, "TELEMETRY", "application/x-subrip",
            UploadAdmissionPolicy.TelemetryMaxBytes, ct);
        return telemetry is null ? null : new(pin.Snapshot, video, telemetry);
    }

    public Task<bool> CompleteAsync(DroneClipWork work, DroneClipGpsResult result, DateTimeOffset now, CancellationToken ct)
    {
        var validState = result.State is "PASSED" or "GPS_GAP" or "SUPPLEMENT_REQUIRED" or "SYSTEM_RETRY" or "SYSTEM_ERROR";
        var validPayload = result.State == "PASSED"
            ? result.Reason is null && result.Flown.Count > 0 && result.Flown.All(range => range.FromM >= 0 && range.ToM > range.FromM)
            : result.Reason is { Length: > 0 and <= 128 } && result.Flown.Count == 0;
        if (!validState || !validPayload)
            throw new ArgumentException("Invalid drone clip processing result.", nameof(result));

        return db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct);
            // Same mission-first order as supplementation. Locking the mission before
            // checking the lease and files joins coverage publication to replacement.
            var locked = await db.Database.SqlQuery<Guid>($"""
                SELECT Id AS [Value] FROM dbo.DroneMissions WITH (UPDLOCK,HOLDLOCK)
                WHERE Id={work.MissionId} AND ProjectId={work.ProjectId} AND State=N'ACCEPTED'
                """).SingleOrDefaultAsync(ct);
            if (locked == Guid.Empty || await SourceAsync(work, now, ct) is not { } source) return false;

            var state = result.State == "SYSTEM_RETRY" && work.Attempts >= MaxAttempts ? "SYSTEM_ERROR" : result.State;
            DateTimeOffset? nextAttempt = state == "SYSTEM_RETRY" ? now.AddSeconds(30) : null;
            var flown = state == "PASSED"
                ? JsonSerializer.Serialize(result.Flown.Select(range => new { range.FromM, range.ToM }), Json) : null;
            var affected = await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneMissionClips
                SET State={state}, Reason={result.Reason}, Flown={flown}, LeaseId=NULL, LeaseExpiresAt=NULL,
                    NextAttemptAt={nextAttempt}
                WHERE Id={work.ClipId} AND MissionId={work.MissionId} AND LegId={work.LegId} AND Generation={work.Generation}
                    AND IsCurrent=1 AND LeaseId={work.LeaseId} AND LeaseExpiresAt>{now} AND Attempts={work.Attempts}
                """, ct);
            if (affected != 1) return false;
            if (state == "PASSED" && work.TelemetryFileId is null)
                await DroneAiSource.EnqueueAsync(db, work, source, now, ct);

            await db.Database.ExecuteSqlInterpolatedAsync($"""
                UPDATE dbo.DroneMissions SET State=State WHERE Id={work.MissionId}
                """, ct);
            await tx.CommitAsync(ct);
            return true;
        });
    }

    private Task<bool> CanProcessAsync(Pending candidate, DateTimeOffset now, CancellationToken ct)
        => CrewTaskRouteResolver.EligibleAssignees(db, candidate.ProjectId, UserRoleCode.DroneOperator, now)
            .AnyAsync(op => op.Id == candidate.OperatorId, ct);

    private Task<DroneClipFile?> ReadFileAsync(Pending pin, Guid fileId, string? sha256, string purpose, string mime,
        long maximum, CancellationToken ct)
        => (from file in db.Files.AsNoTracking()
            join upload in db.UploadSessions.AsNoTracking() on file.Id equals upload.FileId
            where file.Id == fileId && file.Checksum == sha256 && file.UploadedByUserId == pin.OperatorId &&
                  file.MimeType == mime && file.SizeBytes > 0 && file.SizeBytes <= maximum &&
                  upload.OwnerUserId == pin.OperatorId && upload.ObjectKey == file.StorageUri &&
                  upload.Status == UploadSessionStatus.Verified && upload.SupersededByUploadId == null &&
                  upload.Purpose == purpose && upload.MediaType == mime && upload.ExpectedChecksumSha256 == file.Checksum &&
                  upload.ExpectedSizeBytes == file.SizeBytes &&
                  db.Database.SqlQuery<Guid>($"""
                    SELECT FileId AS [Value] FROM dbo.DroneMissionUploadFiles WHERE MissionId={pin.MissionId}
                    """).Contains(file.Id)
            select new DroneClipFile(file.Id, upload.ObjectKey, file.SizeBytes, file.Checksum)).SingleOrDefaultAsync(ct);
}
