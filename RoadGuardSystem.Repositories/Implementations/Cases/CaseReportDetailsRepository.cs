using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

public sealed class CaseReportDetailsRepository(RoadGuardDbContext db, ICaseWorkflowRepository cases,
    IUploadRepository files) : ICaseReportDetailsRepository
{
    public Task<CaseReportRows> ReadAsync(Guid actor, UserRoleCode role, Guid caseId, DateTimeOffset? beforeReceivedAt,
        Guid? beforeReportId, int take, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token, string? search = null)
        => InReadAsync(async () =>
        {
            await cases.GuardAsync(actor, role, [caseId], null, projectAccess, token);
            var query = from link in db.Set<HuyCaseReportLink>().AsNoTracking()
                        join report in db.Reports.AsNoTracking() on link.ReportId equals report.Id
                        where link.CaseId == caseId && link.EndedAt == null
                        select report;
            if (search is not null)
            {
                if (Guid.TryParse(search, out var exact)) query = query.Where(r => r.Id == exact);
                else if (await DisplayCodes.InstalledAsync(db, token))
                {
                    var matches = DisplayCodes.Query(db, "REPORT").Where(row => row.Code == search);
                    query = query.Where(r => matches.Any(code => code.ObjectId == r.Id));
                }
                else query = query.Where(r => false);
            }
            if (beforeReceivedAt is DateTimeOffset received && beforeReportId is Guid id)
                query = query.Where(r => r.ReceivedAt < received || r.ReceivedAt == received && r.Id.CompareTo(id) < 0);
            var heads = await query.OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.Id)
                .Select(r => new { r.Id, r.ReceivedAt }).Take(take).ToArrayAsync(token);
            var ids = heads.Select(h => h.Id).ToArray();
            var reports = await db.Reports.AsNoTracking().AsSplitQuery().Where(r => ids.Contains(r.Id))
                .Include(r => r.OriginalEvidence).Include(r => r.Supplements).ThenInclude(s => s.Evidence)
                .ToDictionaryAsync(r => r.Id, token);
            var ownerIds = reports.Values.Select(r => r.ReporterUserId).Distinct().ToArray();
            var owners = await db.Users.AsNoTracking().Where(u => ownerIds.Contains(u.Id))
                .Select(u => new { u.Id, u.DisplayName, u.PhoneNumber, u.PhoneNumberConfirmed })
                .ToDictionaryAsync(u => u.Id, token);
            var caseCode = await DisplayCodes.GetAsync(db, "CASE", caseId, token);
            var reportCodes = await DisplayCodes.MapAsync(db, "REPORT", ids, token);
            var progress = await ReadProgressAsync(caseId, ids, token);
            var rows = heads.Select(h =>
            {
                var r = reports[h.Id];
                if (!owners.TryGetValue(r.ReporterUserId, out var owner))
                    throw new CaseWorkflowException(409, "source_not_ready");
                return new CaseReportRow(r.Id, r.ReporterUserId, owner.DisplayName, owner.PhoneNumber,
                    owner.PhoneNumberConfirmed, r.Description, r.ReceivedAt,
                    r.OriginalEvidence.OrderBy(e => e.Id).Select(Evidence).ToArray(),
                    r.Supplements.OrderBy(s => s.ReceivedAt).ThenBy(s => s.Id)
                        .Select(s => new CaseSupplementRow(s.Id, s.Description, s.ReceivedAt,
                            s.Evidence.OrderBy(e => e.Id).Select(Evidence).ToArray())).ToArray(), progress[r.Id], caseCode, reportCodes.GetValueOrDefault(r.Id));
            }).ToArray();
            return new CaseReportRows(rows, rows.Length == take);
        }, token);

    private async Task<Dictionary<Guid, CaseProgressRow>> ReadProgressAsync(Guid caseId, Guid[] ids, CancellationToken token)
    {
        if (ids.Length == 0) return [];
        var assigned = await db.IncidentCases.AnyAsync(c => c.Id == caseId && c.ProjectId != null, token);
        var rejected = await ReporterRepairProgress.HasNoDefectConclusionAsync(db, caseId, token);
        var status = rejected ? "REJECTED" : assigned ? "ACCEPTED" : "PROCESSING";
        var rows = ids.ToDictionary(id => id, _ => new CaseProgressRow(status, 0, 0));
        if (rejected || !assigned) return rows;

        var published = await db.Set<HuyPublicationRecipient>()
            .Where(r => ids.Contains(r.ReportId) && r.RepairProgressStatus != null)
            .Select(r => r.ReportId).Distinct().ToArrayAsync(token);
        foreach (var id in published)
        {
            // Use M13's current recipient, lineage and acceptance checks after a merge or split.
            var current = await ReporterRepairProgress.PublishedAsync(db, id, token);
            if (current is null) continue;
            rows[id] = new(current.Status == "ACCEPTED" ? "REPAIRED" : status,
                current.ItemStatuses.Count(s => s == "COMPLETED"), current.ItemStatuses.Length);
        }
        return rows;
    }

    public Task<CasePreviewFile> PreviewAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId, Guid fileId,
        Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token)
        => InReadAsync<CasePreviewFile>(async () =>
        {
            await cases.GuardAsync(actor, role, [caseId], null, projectAccess, token);
            var source = await (from link in db.Set<HuyCaseReportLink>().AsNoTracking()
                                join incident in db.IncidentCases on link.CaseId equals incident.Id
                                join report in db.Reports on link.ReportId equals report.Id
                                where link.CaseId == caseId && link.ReportId == reportId && link.EndedAt == null
                                    && incident.Status == IncidentCaseStatus.Unassigned && incident.ProjectId == null
                                select new
                                {
                                    link.Id,
                                    report.ReporterUserId,
                                    CaseVersion = EF.Property<byte[]>(incident, "RowVersion"),
                                    ReportVersion = EF.Property<byte[]>(report, "RowVersion")
                                }).SingleOrDefaultAsync(token);
            if (source is null) throw new CaseWorkflowException(404, "not_found");

            var originals = db.Reports.Where(r => r.Id == reportId).SelectMany(r => r.OriginalEvidence);
            var supplements = db.Set<ReportSupplement>().Where(s => s.ReportId == reportId).SelectMany(s => s.Evidence);
            var versions = await originals.Where(e => e.FileId == fileId).Select(e => e.FileVersion)
                .Concat(supplements.Where(e => e.FileId == fileId).Select(e => e.FileVersion))
                .ToArrayAsync(token);
            if (versions.Length == 0) throw new CaseWorkflowException(404, "not_found");

            var file = await (from stored in db.Files.AsNoTracking()
                              join scope in db.FileScopes on stored.Id equals scope.FileId
                              join upload in db.UploadSessions on stored.Id equals upload.FileId
                              where stored.Id == fileId && upload.SupersededByUploadId == null
                                  && stored.UploadedByUserId == source.ReporterUserId
                                  && scope.OwnerUserId == source.ReporterUserId && upload.OwnerUserId == source.ReporterUserId
                                  && scope.ProjectId == null && scope.TargetId == null
                                  && scope.Purpose == "REPORT_PHOTO" && upload.Purpose == "REPORT_PHOTO"
                                  && stored.StorageUri == upload.ObjectKey && stored.MimeType == upload.MediaType
                              select new { stored.StorageUri, stored.MimeType, upload.Status, upload.RowVersion })
                .SingleOrDefaultAsync(token);
            if (file is null) throw new CaseWorkflowException(404, "not_found");
            var version = Convert.ToBase64String(file.RowVersion);
            if (file.Status != UploadSessionStatus.Verified || file.MimeType is not ("image/jpeg" or "image/png") ||
                versions.Any(pinned => pinned != version))
                throw new CaseWorkflowException(403, "evidence_forbidden");
            return new(file.MimeType, file.StorageUri, new(source.Id, Convert.ToBase64String(source.CaseVersion),
                Convert.ToBase64String(source.ReportVersion), version));
        }, token);

    public Task<CaseEvidenceContent> DownloadAsync(Guid actor, UserRoleCode role, Guid caseId, Guid reportId,
        Guid evidenceId, Func<Guid, CancellationToken, Task<bool>> projectAccess, CancellationToken token)
        => InReadAsync(async () =>
        {
            await cases.GuardAsync(actor, role, [caseId], null, projectAccess, token);
            if (!await db.Set<HuyCaseReportLink>().AsNoTracking().AnyAsync(l => l.CaseId == caseId &&
                l.ReportId == reportId && l.EndedAt == null, token))
                throw new CaseWorkflowException(404, "not_found");
            var report = await db.Reports.AsNoTracking().AsSplitQuery().Where(r => r.Id == reportId)
                .Include(r => r.OriginalEvidence).Include(r => r.Supplements).ThenInclude(s => s.Evidence)
                .SingleOrDefaultAsync(token);
            var evidence = report?.OriginalEvidence.Concat(report.Supplements.SelectMany(s => s.Evidence))
                .SingleOrDefault(e => e.Id == evidenceId);
            if (evidence is null) throw new CaseWorkflowException(404, "not_found");
            var file = await files.GetFileMetadataAsync(evidence.FileId, token);
            if (file is null || file.OwnerUserId != report!.ReporterUserId || file.ProjectId is not null ||
                file.TargetId is not null || file.Purpose != "REPORT_PHOTO")
                throw new CaseWorkflowException(404, "not_found");
            if (file.Status != "VERIFIED") throw new CaseWorkflowException(409, "source_not_ready");
            if (file.Version != evidence.FileVersion) throw new CaseWorkflowException(412, "concurrency_conflict");
            var stream = await files.OpenFileAsync(file.ObjectKey, token);
            return new CaseEvidenceContent(stream, file.MediaType, file.Version);
        }, token);

    private static CaseEvidenceRow Evidence(ReportEvidence e) => new(e.Id, e.FileId, e.FileVersion, e.SupplementId,
        e.CaptureMetadata?.CapturedAt, e.CaptureMetadata?.LocationSource.ToString().ToUpperInvariant() ?? "UNKNOWN",
        e.CaptureMetadata?.Latitude, e.CaptureMetadata?.Longitude, e.CaptureMetadata?.AccuracyMeters);

    private Task<T> InReadAsync<T>(Func<Task<T>> action, CancellationToken token) =>
        db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = await db.Database.BeginTransactionAsync(token);
            var result = await action();
            await transaction.CommitAsync(token);
            return result;
        });
}
