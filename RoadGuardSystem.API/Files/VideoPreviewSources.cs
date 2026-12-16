using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.API.Files;

public sealed record PreviewSource(Guid Id, string Checksum, long SizeBytes, string ObjectKey, bool IsDroneMission = false);

public sealed class VideoPreviewSources(RoadGuardDbContext db)
{
    private IQueryable<StoredFile> Submitted =>
        from file in db.Files.AsNoTracking()
        join upload in db.UploadSessions on file.Id equals upload.FileId
        where upload.Status == UploadSessionStatus.Verified && upload.Purpose == "SURVEY_VIDEO" &&
            db.SurveyFiles.Any(s => s.FileId == file.Id && s.Checksum == file.Checksum &&
                s.FileType == SurveyFileType.Video && s.SyncStatus == SurveyFileSyncStatus.ServerConfirmed)
        select file;

    private sealed record AttachedVideo(Guid FileId, Guid MissionId, Guid ProjectId, Guid OperatorId, string VideoSha256);

    private sealed class SourceRow
    {
        public Guid Id { get; init; }
        public required string Checksum { get; init; }
        public long SizeBytes { get; init; }
        public required string ObjectKey { get; init; }
        public bool IsDroneMission { get; init; }
    }

    private async Task<IQueryable<SourceRow>> Sources(CancellationToken token)
    {
        var installed = await db.Database.SqlQueryRaw<int>("""
            SELECT CASE WHEN OBJECT_ID(N'dbo.DroneMissionUploadFiles', N'U') IS NULL THEN 0
              WHEN OBJECT_ID(N'dbo.DroneMissionClips', N'U') IS NULL OR OBJECT_ID(N'dbo.DroneMissions', N'U') IS NULL THEN 1
              ELSE 2 END AS [Value]
            """).SingleAsync(token);
        var survey = Submitted;
        // A mission-bound upload must never regain access via a legacy SurveyFiles link.
        if (installed != 0)
        {
            var bound = db.Database.SqlQueryRaw<Guid>("SELECT FileId AS [Value] FROM dbo.DroneMissionUploadFiles");
            survey = survey.Where(f => !bound.Contains(f.Id));
        }
        var legacy = survey.Select(f => new SourceRow { Id = f.Id, Checksum = f.Checksum, SizeBytes = f.SizeBytes, ObjectKey = f.StorageUri, IsDroneMission = false });
        if (installed != 2) return legacy;
        var current = db.Database.SqlQueryRaw<AttachedVideo>("""
            SELECT b.FileId,m.Id AS MissionId,m.ProjectId,m.OperatorId,c.VideoSha256
            FROM dbo.DroneMissionUploadFiles b
            JOIN dbo.DroneMissions m ON m.Id=b.MissionId
            JOIN dbo.DroneMissionClips c ON c.MissionId=m.Id AND c.VideoFileId=b.FileId
            WHERE c.IsCurrent=1 AND m.State=N'ACCEPTED'
            """);
        var missions =
            from file in db.Files.AsNoTracking()
            join clip in current on file.Id equals clip.FileId
            join scope in db.FileScopes on file.Id equals scope.FileId
            join upload in db.UploadSessions on file.Id equals upload.FileId
            where scope.ProjectId == clip.ProjectId && scope.TargetId == clip.MissionId &&
                scope.Purpose == "SURVEY_VIDEO" && scope.OwnerUserId == clip.OperatorId &&
                file.UploadedByUserId == clip.OperatorId && file.MimeType == "video/mp4" &&
                file.SizeBytes > 0 && file.SizeBytes <= UploadAdmissionPolicy.VideoMaxBytes &&
                file.Checksum == clip.VideoSha256 && file.StorageUri == upload.ObjectKey &&
                upload.OwnerUserId == clip.OperatorId && upload.SupersededByUploadId == null &&
                upload.Purpose == "SURVEY_VIDEO" && upload.MediaType == "video/mp4" &&
                upload.Status == UploadSessionStatus.Verified && upload.ExpectedSizeBytes == file.SizeBytes &&
                upload.ExpectedChecksumSha256 == file.Checksum
            select new SourceRow { Id = file.Id, Checksum = file.Checksum, SizeBytes = file.SizeBytes, ObjectKey = file.StorageUri, IsDroneMission = true };
        return legacy.Concat(missions);
    }

    public async Task<bool> ExistsAsync(Guid id, string checksum, CancellationToken token) =>
        await (await Sources(token)).AnyAsync(s => s.Id == id && s.Checksum == checksum, token);

    public async Task<List<PreviewSource>> PageAsync(int offset, int count, CancellationToken token) =>
        await (await Sources(token)).OrderBy(s => s.Id).Skip(offset).Take(count)
            .Select(row => new PreviewSource(row.Id, row.Checksum, row.SizeBytes, row.ObjectKey, row.IsDroneMission))
            .ToListAsync(token);
}
