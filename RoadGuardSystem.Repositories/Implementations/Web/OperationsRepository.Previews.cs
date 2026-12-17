using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Web;

namespace RoadGuardSystem.Repositories.Implementations.Web;

public sealed partial class OperationsRepository
{
    private sealed record PreviewTarget(Guid ProjectId, Guid CardId, Guid? TaskId = null, Guid? DefectId = null, Guid? ResultId = null);
    private sealed record PreviewSource(Guid CardId, Guid FileId, Guid SourceId, Guid CrewId, Guid ProjectId,
        Guid TaskId, string Purpose, string ChecksumSha256, string MediaType, long SizeBytes, DateTimeOffset ReceivedAt);

    // Batch the field-capture subset of W35. A Reporter or AI file is never a fallback for missing crew evidence.
    private async Task<Dictionary<Guid, CrewTaskEvidence>> PreviewsAsync(OperationsScope scope,
        IEnumerable<PreviewTarget> targets, CancellationToken token)
    {
        var cards = targets.ToArray();
        if (cards.Length == 0 || !await db.Database.SqlQueryRaw<bool>("""
            SELECT CAST(CASE WHEN OBJECT_ID(N'dbo.CrewTaskResults', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureSources', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureAdmissions', N'U') IS NOT NULL
                AND OBJECT_ID(N'dbo.CrewTaskCaptureUploads', N'U') IS NOT NULL THEN 1 ELSE 0 END AS bit) AS [Value]
            """).SingleAsync(token)) return [];

        var sources = db.Database.SqlQuery<PreviewSource>($"""
            SELECT c.CardId, proof.FileId, proof.SourceId, s.CrewId, s.ProjectId, s.TaskId, s.Purpose,
                s.ChecksumSha256, s.MediaType, s.SizeBytes, r.ReceivedAt
            FROM OPENJSON({JsonSerializer.Serialize(cards)}) WITH (ProjectId uniqueidentifier, CardId uniqueidentifier,
                TaskId uniqueidentifier, DefectId uniqueidentifier, ResultId uniqueidentifier) c
            JOIN dbo.CrewTaskResults r ON r.ProjectId=c.ProjectId
                AND (c.TaskId=r.TaskId OR c.DefectId=r.DefectId OR c.ResultId=r.Id)
            JOIN dbo.CrewTasks t ON t.Id=r.TaskId AND t.ProjectId=r.ProjectId
            CROSS APPLY OPENJSON(r.ResultJson, '$.evidenceRefs')
                WITH (FileId uniqueidentifier '$.fileId', SourceId uniqueidentifier '$.sourceId') proof
            JOIN dbo.CrewTaskCaptureUploads u ON u.FileId=proof.FileId
            JOIN dbo.CrewTaskCaptureAdmissions a ON a.Id=u.AdmissionId
            JOIN dbo.CrewTaskCaptureSources s ON s.Id=a.SourceId AND s.OriginId=proof.SourceId
                AND s.ProjectId=r.ProjectId AND s.TaskId=r.TaskId AND s.AssignmentId=r.AssignmentId AND s.Round=r.Round
            WHERE r.Kind<>'NORMAL' AND (t.Kind<>'NORMAL' OR t.PackageId IS NULL OR r.Kind<>'VERIFICATION')
                AND ({scope.Role == UserRoleCode.Supervisor}=0 OR (r.Kind='FAST_TRACK' AND r.State='ACCEPTED'))
                AND s.MediaType IN ('image/jpeg','image/png')
            """);
        var photos = await (from s in sources
                            join file in db.Files.AsNoTracking() on s.FileId equals file.Id
                            join binding in db.FileScopes on s.FileId equals binding.FileId
                            join upload in db.UploadSessions.AsNoTracking() on s.FileId equals upload.FileId
                            where file.UploadedByUserId == s.CrewId && binding.ProjectId == s.ProjectId && binding.TargetId == s.TaskId
                                && binding.OwnerUserId == s.CrewId && upload.OwnerUserId == s.CrewId
                                && EF.Functions.Collate(binding.Purpose, "Latin1_General_100_BIN2") == s.Purpose
                                && EF.Functions.Collate(upload.Purpose, "Latin1_General_100_BIN2") == s.Purpose
                                && EF.Functions.Collate(file.Checksum, "Latin1_General_100_BIN2") == s.ChecksumSha256
                                && EF.Functions.Collate(upload.ExpectedChecksumSha256, "Latin1_General_100_BIN2") == s.ChecksumSha256
                                && EF.Functions.Collate(file.MimeType, "Latin1_General_100_BIN2") == s.MediaType
                                && EF.Functions.Collate(upload.MediaType, "Latin1_General_100_BIN2") == s.MediaType
                                && file.SizeBytes == s.SizeBytes && upload.ExpectedSizeBytes == s.SizeBytes
                                && upload.SupersededByUploadId == null && upload.Status == UploadSessionStatus.Verified
                            orderby s.ReceivedAt descending, s.FileId, s.SourceId
                            select new { s.CardId, s.FileId, s.SourceId, Upload = upload }).ToArrayAsync(token);
        return photos.Where(p => p.Upload.HasOwnedMultipartKey()).DistinctBy(p => p.CardId)
            .ToDictionary(p => p.CardId, p => new CrewTaskEvidence(p.FileId, p.SourceId));
    }
}
