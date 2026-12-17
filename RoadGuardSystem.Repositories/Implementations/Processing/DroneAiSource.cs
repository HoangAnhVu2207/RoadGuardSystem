using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Repositories.Processing;

namespace RoadGuardSystem.Repositories.Implementations.Processing;

internal static class DroneAiSource
{
    private static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
    private sealed record Leg(Guid LegId, decimal FromM, decimal ToM, string StripId);
    private sealed record Plan(Leg[] Legs, DroneRequiredCell[] Cells);
    private sealed record Origin(Guid OperatorId, Guid DroneId);
    private sealed record Clip(Guid MissionId, Guid OperatorId, Guid ClipId, Guid LegId, int Generation,
        string VideoSha256, string Snapshot, string Flown);

    private static Task<bool> InstalledAsync(RoadGuardDbContext db, CancellationToken ct) =>
        db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.DroneAiSources',N'U') IS NULL THEN 0 ELSE 1 END AS bit) AS [Value]
            """).SingleAsync(ct);

    // Enrol only the generation whose GPS publication holds the mission lock. No historical sweep.
    internal static async Task EnqueueAsync(RoadGuardDbContext db, DroneClipWork work, DroneClipInputSource input,
        DateTimeOffset now, CancellationToken ct)
    {
        if (!await InstalledAsync(db, ct)) return;
        var origin = await db.Database.SqlQuery<Origin>($"""
            SELECT OperatorId, DroneId FROM dbo.DroneMissions WHERE Id={work.MissionId} AND ProjectId={work.ProjectId}
            """).SingleAsync(ct);
        var plan = JsonSerializer.Deserialize<Plan>(input.Snapshot, Web)!;
        var leg = plan.Legs.Single(l => l.LegId == work.LegId);
        var cells = plan.Cells.Where(c => c.StripId == leg.StripId && c.Range.FromM < leg.ToM && c.Range.ToM > leg.FromM)
            .OrderBy(c => c.Range.FromM).ToArray();
        var ids = cells.Select(c => c.SegmentId).Distinct().ToArray();
        var sets = await db.RoadSegments.Where(s => ids.Contains(s.Id))
            .ToDictionaryAsync(s => s.Id, s => s.SegmentSetId, ct);
        var scopes = cells.GroupBy(c => new { routeVersionId = c.SectionVersionId, segmentSetId = sets[c.SegmentId] })
            .Select(g => new { g.Key.routeVersionId, g.Key.segmentSetId, segmentIds = g.Select(c => c.SegmentId).Distinct() });
        var manifest = JsonSerializer.Serialize(new[] { new { fileId = input.Video.Id, purpose = "SURVEY_VIDEO",
            checksumSha256 = input.Video.Sha256, sizeBytes = input.Video.Bytes } });
        // The legacy survey FK anchors the start of the leg. ScopeManifest carries every crossed section.
        var survey = Survey.Create(Guid.NewGuid(), null, work.ProjectId, cells[0].SectionVersionId,
            SurveyType.Periodic, SurveyStatus.Submitted, false, null, null);
        var data = SurveyDataVersion.Create(Guid.NewGuid(), survey.Id, 1, SurveyDataVersionStatus.ServerConfirmed,
            SurveyDataIntegrityStatus.Passed, now, SurveyDataConfirmationActor.Backend, manifest);
        data.SetSubmissionProvenance(origin.OperatorId, "[]");
        var intent = OutboxMessage.Create(Guid.NewGuid(), SurveyVideoGpsChecks.IntentType, now, data.Id,
            JsonSerializer.Serialize(new { gpsGateRequired = true, work.MissionId, work.ClipId }));
        // Use a separate tracker inside the GPS transaction, without flushing caller-owned changes on retries.
        var options = new DbContextOptionsBuilder<RoadGuardDbContext>()
            .UseSqlServer(db.Database.GetDbConnection(), sql => sql.UseNetTopologySuite()).Options;
        await using var writes = new RoadGuardDbContext(options);
        await writes.Database.UseTransactionAsync(db.Database.CurrentTransaction!.GetDbTransaction(), ct);
        writes.AddRange(survey, data, intent);
        writes.Entry(data).Property(d => d.ScopeManifest).CurrentValue = JsonSerializer.Serialize(scopes);
        writes.Entry(data).Property(d => d.DeviceId).CurrentValue = origin.DroneId;
        await writes.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT dbo.DroneAiSources(ClipId,MissionId,ProjectId,DatasetId)
            VALUES({work.ClipId},{work.MissionId},{work.ProjectId},{data.Id})
            """, ct);
    }

    internal static async Task<AiVideoSource?> ReadAsync(RoadGuardDbContext db, Guid dataset, Guid project, Guid fileId,
        CancellationToken ct, bool historical = false)
    {
        if (!await InstalledAsync(db, ct)) return null;
        var clip = await db.Database.SqlQuery<Clip>($"""
            SELECT m.Id MissionId,m.OperatorId,c.Id ClipId,c.LegId,c.Generation,c.VideoSha256,m.Snapshot,c.Flown
            FROM dbo.DroneAiSources x JOIN dbo.DroneMissions m ON m.Id=x.MissionId AND m.ProjectId=x.ProjectId
            JOIN dbo.DroneMissionClips c ON c.Id=x.ClipId AND c.MissionId=m.Id
            JOIN dbo.DroneMissionUploadFiles u ON u.FileId=c.VideoFileId AND u.MissionId=m.Id
            WHERE x.DatasetId={dataset} AND x.ProjectId={project} AND c.VideoFileId={fileId}
                AND m.State=N'ACCEPTED' AND (c.IsCurrent=1 OR {historical}=1) AND c.State=N'PASSED' AND c.Flown IS NOT NULL
                AND c.TelemetryFileId IS NULL
            """).SingleOrDefaultAsync(ct);
        if (clip is null) return null;
        var row = await (from data in db.SurveyDataVersions.AsNoTracking()
                         join survey in db.Surveys on data.SurveyId equals survey.Id
                         join scope in db.FileScopes on survey.ProjectId equals scope.ProjectId
                         join file in db.Files on scope.FileId equals file.Id
                         join upload in db.UploadSessions on file.Id equals upload.FileId
                         where data.Id == dataset && survey.ProjectId == project && survey.SurveyRequestId == null &&
                             data.SubmittedBy == clip.OperatorId && data.Status == SurveyDataVersionStatus.ServerConfirmed &&
                             data.IntegrityStatus == SurveyDataIntegrityStatus.Passed && file.Id == fileId &&
                             scope.TargetId == clip.MissionId && scope.Purpose == "SURVEY_VIDEO" && scope.OwnerUserId == clip.OperatorId &&
                             upload.OwnerUserId == clip.OperatorId && file.UploadedByUserId == clip.OperatorId &&
                             upload.Status == UploadSessionStatus.Verified && upload.SupersededByUploadId == null &&
                             upload.Purpose == scope.Purpose && file.Checksum == clip.VideoSha256 && upload.ExpectedChecksumSha256 == file.Checksum &&
                             upload.ExpectedSizeBytes == file.SizeBytes && upload.MediaType == file.MimeType && file.MimeType == "video/mp4" &&
                             upload.ObjectKey == file.StorageUri
                         select new { data.ScopeManifest, file.StorageUri, file.SizeBytes, upload.RowVersion }).SingleOrDefaultAsync(ct);
        return row is null ? null : new(dataset, project, fileId, clip.OperatorId, row.StorageUri, clip.VideoSha256,
            row.SizeBytes, row.ScopeManifest, Convert.ToBase64String(row.RowVersion),
            Drone: new(clip.MissionId, clip.ClipId, clip.LegId, clip.Generation, clip.Snapshot, clip.Flown));
    }
}
