using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

internal static class ReporterRepairPublication
{
    internal static async Task PublishAsync(RoadGuardDbContext db, Guid project, Guid[] normalDefects,
        Guid[] fastTrackResults, DateTimeOffset now, Guid correlation, CancellationToken ct)
    {
        var affected = normalDefects.ToHashSet();
        if (fastTrackResults.Length > 0)
        {
            var ids = JsonSerializer.Serialize(fastTrackResults);
            var direct = await db.Database.SqlQuery<Guid>($"""
                SELECT r.DefectId AS [Value] FROM dbo.CrewTaskResults r WHERE r.ProjectId={project} AND r.DefectId IS NOT NULL
                    AND EXISTS (SELECT 1 FROM OPENJSON({ids}) j WHERE TRY_CONVERT(uniqueidentifier,j.[value])=r.Id)
                """).ToArrayAsync(ct);
            affected.UnionWith(direct);
        }
        if (affected.Count == 0 && fastTrackResults.Length == 0) return;
        var reportIds = (await (from head in db.Set<HuyCandidateSourceHead>()
                                join link in db.Set<HuyDefectSourceLink>() on head.DecisionId equals link.DecisionId
                                where head.SourceKind == CandidateSourceKind.Report && link.SourceKind == CandidateSourceKind.Report &&
                                    head.SourceId == link.SourceId && link.EndedAt == null && affected.Contains(link.DefectId)
                                select link.SourceId).Distinct().ToArrayAsync(ct)).ToHashSet();
        if (await ReporterVerificationPoint.IsAvailableAsync(db, ct))
        {
            var fieldReports = await (from link in db.Set<PointDefectLink>()
                                      join point in db.Set<ReporterVerificationPoint>() on link.PointId equals point.Id
                                      where point.ProjectId == project && link.ProjectId == project && link.EndedAt == null &&
                                          (affected.Contains(link.DefectId) || fastTrackResults.Contains(link.ResultId))
                                      select point.ReportId).Distinct().ToArrayAsync(ct);
            reportIds.UnionWith(fieldReports);
        }
        var recipients = await (from link in db.Set<HuyCaseReportLink>()
                                join incident in db.IncidentCases on link.CaseId equals incident.Id
                                where reportIds.Contains(link.ReportId) && link.EndedAt == null && incident.ProjectId == project
                                orderby link.CaseId, link.ReportId
                                select new { link.ReportId, Incident = incident }).ToArrayAsync(ct);
        foreach (var recipient in recipients)
        {
            var incident = recipient.Incident;
            if (!incident.ActiveReportIds.Contains(recipient.ReportId) ||
                await ReporterRepairProgress.HasNoDefectConclusionAsync(db, incident.Id, ct)) continue;
            var defects = await ReporterRepairProgress.ReadDefectsAsync(db, recipient.ReportId, ct);
            var current = await ReporterRepairProgress.ResolveAsync(db, project, defects, ct);
            if (current is not { Status: "ACCEPTED", PublicRepairResultIds.Length: > 0 } ||
                (await ReporterRepairProgress.PublishedAsync(db, recipient.ReportId, ct))?.Status == "ACCEPTED")
                continue;
            var facts = CasePublicationRecipientFacts.Create(recipient.ReportId, defects, []);
            var publication = incident.Publish(Guid.NewGuid(), [recipient.ReportId], defects, [],
                "Hư hỏng đã được sửa xong.", now, CasePublicationPrerequisites.Create([facts]));
            db.Set<CasePublication>().Add(publication);
            db.Set<HuyPublicationRecipient>().Add(new()
            {
                PublicationId = publication.Id,
                ReportId = recipient.ReportId,
                RepairProgressStatus = current.Status,
                RepairAcceptanceFingerprint = current.AcceptanceFingerprint
            });
            foreach (var defect in defects)
                db.Set<HuyPublicationDefect>().Add(new() { PublicationId = publication.Id, DefectId = defect });
            db.Entry(incident).Property<long>("Revision").CurrentValue++;
            await ReporterRepairProgress.NotifyCompletionAsync(db, recipient.ReportId, publication.Id, now, correlation, ct);
        }
    }

    internal static async Task<Photo[]> ReadPhotosAsync(RoadGuardDbContext db, Guid reportId,
        ReporterRepairProgress.Progress? progress, CancellationToken ct)
    {
        if (progress is not { Status: "ACCEPTED", PublicRepairResultIds.Length: > 0 }) return [];
        var resultIds = JsonSerializer.Serialize(progress.PublicRepairResultIds);
        var files = await db.Database.SqlQuery<Guid>($"""
            SELECT DISTINCT upload.FileId AS [Value]
            FROM dbo.CrewTaskResults r CROSS APPLY OPENJSON(r.ResultJson,'$.after') photo
            JOIN dbo.FileScopes scope ON scope.FileId=TRY_CONVERT(uniqueidentifier,JSON_VALUE(photo.[value],'$.fileId'))
                AND scope.ProjectId=r.ProjectId AND scope.TargetId=r.TaskId AND scope.Purpose='AFTER'
            JOIN dbo.UploadSessions upload ON upload.FileId=scope.FileId AND upload.Purpose='AFTER'
                AND upload.OwnerUserId=scope.OwnerUserId AND upload.Status={(byte)UploadSessionStatus.Verified}
                AND upload.SupersededByUploadId IS NULL
            JOIN dbo.Files f ON f.Id=scope.FileId AND f.StorageUri=upload.ObjectKey
            WHERE r.Kind IN ('NORMAL','FAST_TRACK') AND f.MimeType IN ('image/jpeg','image/png')
                AND EXISTS (SELECT 1 FROM OPENJSON({resultIds}) ids WHERE TRY_CONVERT(uniqueidentifier,ids.[value])=r.Id)
            """).ToArrayAsync(ct);
        return files.Order().Select(file => new Photo(PhotoId(reportId, file), file)).ToArray();
    }

    private static Guid PhotoId(Guid reportId, Guid fileId)
    {
        Span<byte> pair = stackalloc byte[32];
        reportId.TryWriteBytes(pair[..16]);
        fileId.TryWriteBytes(pair[16..]);
        return new Guid(SHA256.HashData(pair).AsSpan(0, 16));
    }

    internal sealed record Photo(Guid Id, Guid FileId);
}
