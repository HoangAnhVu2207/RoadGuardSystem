using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private async Task<(CrewTaskTarget Target, CrewTaskEvidence[] Evidence)> ReadReporterPointAsync(Guid project,
        Guid[] sections, Guid caseId, Guid reportId, Guid pointId, CancellationToken ct)
    {
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) Deny(503, "service_unavailable");
        var point = await (from p in db.Set<ReporterVerificationPoint>().AsNoTracking()
                           join link in db.Set<HuyCaseReportLink>() on new { p.CaseId, p.ReportId } equals new { link.CaseId, link.ReportId }
                           join incident in db.IncidentCases on p.CaseId equals incident.Id
                           where p.Id == pointId && p.CaseId == caseId && p.ReportId == reportId && p.ProjectId == project &&
                               sections.Contains(p.RoadSectionVersionId) && link.EndedAt == null && incident.ProjectId == project &&
                               (incident.Status == IncidentCaseStatus.Open || incident.Status == IncidentCaseStatus.AwaitingEvidence)
                           select p).SingleOrDefaultAsync(ct);
        if (point is null) Deny(422, "invalid_scope");
        var report = await db.Reports.Include(r => r.OriginalEvidence).Include(r => r.Supplements)
            .ThenInclude(s => s.Evidence).AsSplitQuery().SingleAsync(r => r.Id == reportId, ct);
        if (Convert.ToBase64String(db.Entry(report).Property<byte[]>("RowVersion").CurrentValue!) != point.ReportVersion)
            Deny(409, "source_changed");
        var all = report.OriginalEvidence.Concat(report.Supplements.SelectMany(s => s.Evidence)).ToArray();
        var anchor = all.SingleOrDefault(e => e.Id == point.EvidenceId);
        if (anchor is null) Deny(422, "invalid_scope");
        var photos = all.Where(e => e.SupplementId == anchor.SupplementId && e.VerificationState == EvidenceVerificationState.Verified)
            .OrderBy(e => e.Id).ToArray();
        var ids = photos.Select(e => e.FileId).ToArray();
        var uploads = await (from u in db.UploadSessions.AsNoTracking()
                             join scope in db.FileScopes on u.FileId equals scope.FileId
                             where ids.Contains(u.FileId) && u.Status == UploadSessionStatus.Verified && u.SupersededByUploadId == null &&
                                 scope.ProjectId == null && scope.TargetId == null && scope.OwnerUserId == report.ReporterUserId &&
                                 u.OwnerUserId == report.ReporterUserId && u.Purpose == "REPORT_PHOTO" && scope.Purpose == "REPORT_PHOTO"
                             select new { u.FileId, u.RowVersion }).ToArrayAsync(ct);
        if (photos.Length == 0 || photos.Any(e => !uploads.Any(u => u.FileId == e.FileId &&
            Convert.ToBase64String(u.RowVersion) == e.FileVersion))) Deny(409, "source_not_ready");
        return (new(point.Id, null, new((double)point.Latitude, (double)point.Longitude, (double)point.AccuracyMeters), caseId, reportId),
            photos.Select(e => new CrewTaskEvidence(e.FileId, e.Id)).ToArray());
    }

    private async Task<ReporterVerificationPoint?> RecheckParentAsync(Guid project, Guid route, Guid result, Guid point, CancellationToken ct)
    {
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) return null;
        var parent = await db.Set<ReporterVerificationPoint>().AsNoTracking().SingleOrDefaultAsync(p => p.Id == point, ct);
        if (parent is null) return null;
        var current = await db.Set<ReporterFieldSource>().Where(s => s.PointId == point)
            .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
        if (parent.ProjectId != project || current?.ResultId != result || current.RouteId != route ||
            current.State != "VERIFICATION_REQUIRED") Deny(422, "invalid_scope");
        return parent;
    }

    private async Task PinFieldTargetsAsync(CrewTaskRow task, CancellationToken ct)
    {
        var scope = Decode<CrewTaskScope>(task.WorkScope);
        var route = Decode<CrewTaskRouteSnapshot>(task.RouteSnapshot);
        var sections = route.Sections.Select(s => s.RoadSectionVersionId).ToArray();
        foreach (var target in scope.Targets.Where(t => t.CaseId.HasValue))
        {
            var anchor = await ReadReporterPointAsync(task.ProjectId, sections, target.CaseId!.Value,
                target.ReportId!.Value, target.PointId, ct);
            var previous = await db.Set<ReporterFieldSource>().Where(s => s.PointId == target.PointId)
                .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
            if (previous is null && target.SourceResultId is not null ||
                previous is not null && !(previous.State == "ASSIGNED" && previous.TaskId == task.Id ||
                    previous.State == "VERIFICATION_REQUIRED" && previous.ResultId == target.SourceResultId))
                Deny(409, "source_conflict");
            if (target.SourceResultId is null && (target.Point != anchor.Target.Point ||
                anchor.Evidence.Any(photo => !scope.Evidence.Contains(photo)))) Deny(409, "source_changed");
            db.Add(new ReporterFieldSource
            {
                Id = Guid.NewGuid(),
                PointId = target.PointId,
                RouteId = task.RouteId,
                TaskId = task.Id,
                AssignmentId = task.AssignmentId!.Value,
                Round = task.Round
            });
        }
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordFieldResultAsync(CrewTaskRow task, CrewTaskTarget target, Guid resultId, CrewResultEntryInput entry,
        Guid[] files, CancellationToken ct)
    {
        var source = await db.Set<ReporterFieldSource>().Where(s => s.PointId == target.PointId)
            .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
        if (source is null || source.TaskId != task.Id || source.AssignmentId != task.AssignmentId ||
            source.Round != task.Round || source.State != "ASSIGNED") Deny(409, "source_conflict");
        var uploads = await db.UploadSessions.AsNoTracking().Where(u => files.Contains(u.FileId) &&
            u.SupersededByUploadId == null && u.Status == UploadSessionStatus.Verified).ToArrayAsync(ct);
        if (uploads.Length != files.Length) Deny(409, "source_not_ready");
        source.ResultId = resultId;
        source.Kind = entry.Kind;
        source.State = "PENDING_PM";
        source.Outcome = entry.Kind == "FAST_TRACK" ? "CONFIRMED" : entry.Outcome;
        source.Reason = entry.Note?.Trim();
        source.EvidenceJson = JsonSerializer.Serialize(uploads.Select(u =>
            new FieldEvidencePin(Guid.NewGuid(), u.FileId, Convert.ToBase64String(u.RowVersion))));
        await db.SaveChangesAsync(ct);
    }

    private async Task RecordFieldReviewAsync(Guid project, Guid result, Guid pointId, string state, CancellationToken ct)
    {
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) return;
        var current = await db.Set<ReporterFieldSource>().Where(s => s.PointId == pointId)
            .OrderByDescending(s => s.Revision).FirstOrDefaultAsync(ct);
        if (current is null) return;
        if (current.ResultId != result || current.State != "PENDING_PM" ||
            !await db.Set<ReporterVerificationPoint>().AnyAsync(p => p.Id == pointId && p.ProjectId == project, ct))
            Deny(409, "source_conflict");
        if (state == "ACCEPTED" && (current.Outcome == "INSUFFICIENT" ||
            current.Outcome == "NO_DEFECT" && string.IsNullOrWhiteSpace(current.Reason))) Deny(409, "source_not_ready");
        current.State = state;
        await db.SaveChangesAsync(ct);
    }
}
