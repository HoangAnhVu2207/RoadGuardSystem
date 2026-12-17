using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Auditing;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Reports;
using RoadGuardSystem.Repositories.Models.Huy01;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Reports;

namespace RoadGuardSystem.Repositories.Implementations.Reports;

public sealed class ReporterLifecycleException(int status, string code) : Exception
{
    public int Status { get; } = status;
    public string Code { get; } = code;
}

public sealed partial class ReporterLifecycleRepository(RoadGuardDbContext db, IReporterReportRepository intake,
    RoadGuardSystem.Repositories.Cases.ICaseWorkflowRepository? cases = null) : IReporterLifecycleRepository
{
    public Task<OwnReportFact> ReadAsync(Guid actorId, Guid reportId, CancellationToken ct)
        => InReadTransactionAsync(async () => { await GuardAsync(actorId, reportId, [], ct); return await ProjectAsync(reportId, ct); }, ct);

    public Task<OwnReportPageFact> ListAsync(Guid actorId, int pageSize, string? cursor, CancellationToken ct, string? search = null)
        => InReadTransactionAsync(async () =>
        {
            await intake.EnsureCurrentReceiptAccessAsync(actorId, [], ct);
            var query = db.Reports.AsNoTracking().Where(r => r.ReporterUserId == actorId);
            search = string.IsNullOrWhiteSpace(search) ? null : search.Trim().ToUpperInvariant();
            if (search is not null)
            {
                if (search.Length > 80) throw new ReporterLifecycleException(400, "validation_error");
                if (Guid.TryParse(search, out var exact)) query = query.Where(r => r.Id == exact);
                else if (await DisplayCodes.InstalledAsync(db, ct))
                {
                    var matches = DisplayCodes.Query(db, "REPORT").Where(row => row.Code == search);
                    query = query.Where(r => matches.Any(code => code.ObjectId == r.Id));
                }
                else query = query.Where(r => false);
            }
            if (cursor is not null)
            {
                PageCursor value;
                try { value = JsonSerializer.Deserialize<PageCursor>(Convert.FromBase64String(cursor))!; }
                catch (Exception e) when (e is FormatException or JsonException) { throw new ReporterLifecycleException(400, "validation_error"); }
                if (value is null || value.ActorId != actorId || value.Search != search || value.Id == Guid.Empty) throw new ReporterLifecycleException(400, "validation_error");
                query = query.Where(r => r.ReceivedAt < value.CreatedAt || r.ReceivedAt == value.CreatedAt && r.Id.CompareTo(value.Id) < 0);
            }
            var rows = await query.OrderByDescending(r => r.ReceivedAt).ThenByDescending(r => r.Id).Take(pageSize + 1)
                .Select(r => new { r.Id, r.ReceivedAt }).ToArrayAsync(ct);
            var items = new List<OwnReportFact>();
            var codes = await DisplayCodes.MapAsync(db, "REPORT", rows.Take(pageSize).Select(row => row.Id), ct);
            foreach (var row in rows.Take(pageSize)) items.Add(await ProjectAsync(row.Id, ct, codes));
            var last = rows.Take(pageSize).LastOrDefault();
            return new OwnReportPageFact(items, rows.Length > pageSize && last is not null
                ? Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(new PageCursor(actorId, last.ReceivedAt, last.Id, search))) : null);
        }, ct);

    public async Task GuardAsync(Guid actorId, Guid reportId, IReadOnlyList<VerifiedEvidenceReference> evidence, CancellationToken ct)
    {
        await intake.EnsureCurrentReceiptAccessAsync(actorId, [], ct);
        await LockAsync("SELECT CAST(COUNT(*) AS int) AS [Value] FROM [Reports] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={0}", reportId, ct);
        if (!await db.Reports.AsNoTracking().AnyAsync(r => r.Id == reportId && r.ReporterUserId == actorId, ct))
            throw new ReporterLifecycleException(404, "not_found");
        await intake.EnsureCurrentReceiptAccessAsync(actorId, evidence, ct);
    }

    public async Task<OwnReportFact> SupplementAsync(Guid actorId, Guid reportId, string expectedVersion, string description,
        IReadOnlyList<VerifiedEvidenceReference> evidence, Guid? correlationId, CancellationToken ct)
    {
        // Actor, case, report, files; re-check the active link after locking.
        await intake.EnsureCurrentReceiptAccessAsync(actorId, [], ct);
        if (!await db.Reports.AsNoTracking().AnyAsync(r => r.Id == reportId && r.ReporterUserId == actorId, ct))
            throw new ReporterLifecycleException(404, "not_found");
        var link = await db.Set<HuyCaseReportLink>().AsNoTracking().SingleOrDefaultAsync(l => l.ReportId == reportId && l.EndedAt == null, ct)
            ?? throw new ReporterLifecycleException(412, "concurrency_conflict");
        await LockAsync("SELECT CAST(COUNT(*) AS int) AS [Value] FROM [IncidentCases] WITH (UPDLOCK,HOLDLOCK) WHERE [Id]={0}", link.CaseId, ct);
        await GuardAsync(actorId, reportId, evidence, ct);
        if (!await db.Set<HuyCaseReportLink>().AsNoTracking().AnyAsync(l => l.Id == link.Id && l.ReportId == reportId && l.CaseId == link.CaseId && l.EndedAt == null, ct))
            throw new ReporterLifecycleException(412, "concurrency_conflict");
        var report = await db.Reports.Include(r => r.Supplements).ThenInclude(s => s.Evidence).SingleAsync(r => r.Id == reportId, ct);
        if (Convert.ToBase64String(db.Entry(report).Property<byte[]>("RowVersion").CurrentValue!) != expectedVersion)
            throw new ReporterLifecycleException(412, "concurrency_conflict");
        var incident = await db.IncidentCases.SingleAsync(c => c.Id == link.CaseId, ct);
        var now = DateTimeOffset.UtcNow;
        if (!incident.ActiveReportIds.Contains(reportId)) throw new ReporterLifecycleException(409, "reference_scope_conflict");
        // After W08, changing the report version would invalidate the dispatched verification point.
        if (incident.ProjectId.HasValue && await ReporterVerificationPoint.IsAvailableAsync(db, ct) &&
            await db.Set<ReporterVerificationPoint>().AnyAsync(p => p.CaseId == incident.Id && p.ReportId == reportId, ct))
            throw new ReporterLifecycleException(409, "reference_scope_conflict");
        var supplementId = Guid.NewGuid();
        var replacePin = false;
        if (await ReporterSupplementRequest.IsAvailableAsync(db, ct))
        {
            var pending = await db.Set<ReporterSupplementRequest>().SingleOrDefaultAsync(r => r.ReportId == reportId && r.FulfilledAt == null, ct);
            if (pending is not null)
            {
                if (pending.CaseId != incident.Id || incident.ProjectId is not null || incident.Status != IncidentCaseStatus.Unassigned)
                    throw new ReporterLifecycleException(409, "reference_scope_conflict");
                var existingFiles = report.OriginalEvidence.Concat(report.Supplements.SelectMany(s => s.Evidence))
                    .Select(e => e.FileId).ToHashSet();
                if (evidence.Any(e => existingFiles.Contains(e.FileId))) throw new ReporterLifecycleException(409, "source_conflict");
                if (evidence.Count == 0 || !EvidenceCaptureMetadata.IsReporterPin(evidence[0].CaptureMetadata))
                    throw new ReporterLifecycleException(400, "validation_error");
                replacePin = true;
                pending.SupplementId = supplementId;
                pending.FulfilledAt = now;
            }
        }
        var photos = evidence.Select((item, index) => replacePin && index == 0 ? item : item.AsSupportingPhoto()).ToArray();
        report.AddSupplement(supplementId, description, photos, now);
        incident.RegisterSupplement(reportId, now);
        db.Entry(report).Property<long>("Revision").CurrentValue++;
        db.Entry(incident).Property<long>("Revision").CurrentValue++;
        db.AuditLogs.Add(AuditLog.Create(Guid.NewGuid(), actorId, now, "report_supplemented", "Report", reportId,
            null, JsonSerializer.Serialize(new { reportId, caseId = incident.Id }), "Reporter supplement appended",
            "huy01.reporter-supplement", correlationId, ["reportId", "caseId"]));
        await db.SaveChangesAsync(ct);
        return await ProjectAsync(reportId, ct);
    }

    public Task<(Guid FileId, Guid? PublicationId, string? FileVersion, bool IsRepairPhoto)> ResolveDownloadAsync(Guid actorId,
        Guid reportId, Guid evidenceId, CancellationToken ct)
        => InReadTransactionAsync(async () =>
        {
            await GuardAsync(actorId, reportId, [], ct);
            var report = await db.Reports.AsNoTracking().Include(r => r.Supplements).ThenInclude(s => s.Evidence).SingleAsync(r => r.Id == reportId, ct);
            var own = report.OriginalEvidence.Concat(report.Supplements.SelectMany(s => s.Evidence)).SingleOrDefault(e => e.Id == evidenceId);
            if (own is not null) return (own.FileId, (Guid?)null, (string?)own.FileVersion, false);
            var projection = await db.Set<HuyPublicationEvidence>().AsNoTracking()
                .Where(e => e.RecipientReportId == reportId && e.EvidenceId == evidenceId)
                .OrderBy(e => e.PublicationId).FirstOrDefaultAsync(ct);
            if (projection is not null) return (Guid.Empty, (Guid?)projection.PublicationId, (string?)null, false);
            var progress = await ReporterRepairProgress.PublishedAsync(db, reportId, ct);
            var photos = await ReporterRepairPublication.ReadPhotosAsync(db, reportId, progress, ct);
            var photo = photos.SingleOrDefault(row => row.Id == evidenceId);
            if (photo is null) throw new ReporterLifecycleException(404, "not_found");
            return (photo.FileId, (Guid?)null, (string?)null, true);
        }, ct);

    private async Task<OwnReportFact> ProjectAsync(Guid reportId, CancellationToken ct, Dictionary<Guid, string>? codes = null)
    {
        var report = await db.Reports.AsNoTracking().Include(r => r.Supplements).ThenInclude(s => s.Evidence).SingleAsync(r => r.Id == reportId, ct);
        var version = await db.Reports.Where(r => r.Id == reportId).Select(r => EF.Property<byte[]>(r, "RowVersion")).SingleAsync(ct);
        var routing = await (from link in db.Set<HuyCaseReportLink>()
                             join incident in db.IncidentCases on link.CaseId equals incident.Id
                             where link.ReportId == reportId && link.EndedAt == null
                             select new { incident.Id, incident.ProjectId }).SingleAsync(ct);
        var updates = await (from recipient in db.Set<HuyPublicationRecipient>()
                             join p in db.Set<CasePublication>() on recipient.PublicationId equals p.Id
                             where recipient.ReportId == reportId
                             orderby p.PublishedAt, p.Id
                             select new { Publication = p, recipient.RepairProgressStatus, recipient.RepairAcceptanceFingerprint }).AsNoTracking().ToArrayAsync(ct);
        var latest = updates.LastOrDefault(row => row.RepairProgressStatus is not null);
        OwnReportRepairProgressFact? progress = null;
        Guid[] afterPhotoIds = [];
        if (latest is not null && latest.Publication.CaseId == routing.Id &&
            await ReporterRepairProgress.ValidateAsync(db, reportId, routing.ProjectId, latest.Publication,
                latest.RepairProgressStatus!, latest.RepairAcceptanceFingerprint, ct) is { } current)
        {
            progress = new(current.Status, latest.Publication.PublishedAt);
            afterPhotoIds = (await ReporterRepairPublication.ReadPhotosAsync(db, reportId, current, ct))
                .Select(row => row.Id).ToArray();
        }
        var publicStatus = await ResolvePublicStatusAsync(routing.Id, routing.ProjectId, progress?.Status == "ACCEPTED", ct);
        return new(report.Id, report.Description, report.ReceivedAt, Convert.ToBase64String(version),
            report.OriginalEvidence.OrderByDescending(e => e.CaptureMetadata?.Latitude is not null).ThenBy(e => e.Id)
                .Concat(report.Supplements.OrderBy(s => s.ReceivedAt).ThenBy(s => s.Id)
                    .SelectMany(s => s.Evidence.OrderByDescending(e => e.CaptureMetadata?.Latitude is not null).ThenBy(e => e.Id)))
                .Select(e => new OwnReportEvidenceFact(e.Id, e.FileId, e.FileVersion, e.SupplementId, e.CaptureMetadata?.CapturedAt,
                    e.CaptureMetadata?.LocationSource.ToString().ToUpperInvariant() ?? "UNKNOWN", e.CaptureMetadata?.Latitude is decimal lat
                        ? new ReportEvidenceLocationFact(lat, e.CaptureMetadata.Longitude, e.CaptureMetadata.AccuracyMeters) : null)).ToArray(),
            routing.ProjectId is null ? "UNASSIGNED" : "ASSIGNED",
            updates.Select(row => new OwnReportUpdateFact(row.Publication.Id, row.Publication.Summary, row.Publication.PublishedAt, row.Publication.EvidenceIds)).ToArray(),
             report.Supplements.OrderBy(s => s.ReceivedAt).ThenBy(s => s.Id).Select(s => new OwnReportSupplementFact(s.Id, s.Description, s.ReceivedAt)).ToArray(),
             progress, publicStatus, afterPhotoIds, codes is null ? await DisplayCodes.GetAsync(db, "REPORT", reportId, ct)
                 : codes.GetValueOrDefault(reportId));
    }

    private async Task<string> ResolvePublicStatusAsync(Guid caseId, Guid? project, bool complete, CancellationToken ct)
    {
        if (complete) return "REPAIRED";
        if (await ReporterRepairProgress.HasNoDefectConclusionAsync(db, caseId, ct)) return "REJECTED";
        return project.HasValue ? "ACCEPTED" : "PROCESSING";
    }

    private Task<int> LockAsync(string sql, Guid id, CancellationToken ct) => db.Database.SqlQueryRaw<int>(sql, id).SingleAsync(ct);
    private Task<T> InReadTransactionAsync<T>(Func<Task<T>> action, CancellationToken ct)
        => db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            await using var transaction = await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable, ct);
            var result = await action(); await transaction.CommitAsync(ct); return result;
        });
    private sealed record PageCursor(Guid ActorId, DateTimeOffset CreatedAt, Guid Id, string? Search = null);
}
