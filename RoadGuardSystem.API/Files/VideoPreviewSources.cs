using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.API.Files;

public sealed record PreviewSource(Guid Id, string Checksum, long SizeBytes, string ObjectKey);

public sealed class VideoPreviewSources(RoadGuardDbContext db)
{
    private IQueryable<StoredFile> Submitted =>
        from file in db.Files.AsNoTracking()
        join upload in db.UploadSessions on file.Id equals upload.FileId
        where upload.Status == UploadSessionStatus.Verified && upload.Purpose == "SURVEY_VIDEO" &&
            db.SurveyFiles.Any(s => s.FileId == file.Id && s.Checksum == file.Checksum &&
                s.FileType == SurveyFileType.Video && s.SyncStatus == SurveyFileSyncStatus.ServerConfirmed)
        select file;

    public Task<bool> ExistsAsync(Guid id, string checksum, CancellationToken token) =>
        Submitted.AnyAsync(s => s.Id == id && s.Checksum == checksum, token);

    public Task<List<PreviewSource>> PageAsync(int offset, int count, CancellationToken token) =>
        Submitted.OrderBy(s => s.Id).Skip(offset).Take(count)
            .Select(file => new PreviewSource(file.Id, file.Checksum, file.SizeBytes, file.StorageUri))
            .ToListAsync(token);
}
