using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Cases;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Cases;

public sealed record FieldEvidencePin(Guid EvidenceId, Guid FileId, string UploadVersion);
public sealed record B4FieldSource(Guid SourceId, Guid PointId, Guid CaseId, Guid ReportId, Guid RouteId,
    Guid RoadSectionVersionId, Guid ResultId, Guid TaskId, string Outcome, string? Reason, Guid? DefectId,
    string Version, CaseVerificationEvidence[] Evidence, decimal Latitude, decimal Longitude, string? BlockedReason,
    decimal AccuracyMeters, Guid SourceRowId);

public static class B4FieldSources
{
    public static async Task<B4FieldSource[]> ReadAsync(RoadGuardDbContext db, Guid projectId, Guid[] pointIds, CancellationToken ct)
    {
        if (!await ReporterVerificationPoint.IsAvailableAsync(db, ct)) return [];
        var query = from point in db.Set<ReporterVerificationPoint>().AsNoTracking()
                    join link in db.Set<HuyCaseReportLink>() on new { point.CaseId, point.ReportId } equals new { link.CaseId, link.ReportId }
                    join incident in db.IncidentCases on point.CaseId equals incident.Id
                    join report in db.Reports on point.ReportId equals report.Id
                    join source in db.Set<ReporterFieldSource>() on point.Id equals source.PointId
                    where point.ProjectId == projectId && incident.ProjectId == projectId && link.EndedAt == null &&
                        !db.Set<ReporterFieldSource>().Any(newer => newer.PointId == point.Id && newer.Revision > source.Revision)
                    select new { point, source, ReportVersion = EF.Property<byte[]>(report, "RowVersion") };
        if (pointIds.Length > 0) query = query.Where(r => pointIds.Contains(r.point.Id));
        var rows = await query.AsNoTracking().ToArrayAsync(ct);
        if (rows.Length == 0) return [];
        var ids = rows.Select(r => r.point.Id).ToArray();
        var links = await (from link in db.Set<PointDefectLink>().AsNoTracking()
                           join defect in db.Defects on link.DefectId equals defect.Id
                           where ids.Contains(link.PointId) && link.ProjectId == projectId && link.EndedAt == null &&
                               defect.ProjectId == projectId && (defect.Status == DefectStatus.Verified ||
                                   defect.Status == DefectStatus.Resolved || defect.Status == DefectStatus.Closed)
                           select new { link }).ToDictionaryAsync(x => x.link.PointId, ct);
        var pins = rows.ToDictionary(r => r.point.Id, r => JsonSerializer.Deserialize<FieldEvidencePin[]>(r.source.EvidenceJson) ?? []);
        var files = pins.Values.SelectMany(group => group).Select(p => p.FileId).Distinct().ToArray();
        var verified = await (from scope in db.FileScopes.AsNoTracking()
                              join upload in db.UploadSessions on scope.FileId equals upload.FileId
                              where files.Contains(scope.FileId) && scope.ProjectId == projectId &&
                                  upload.Status == UploadSessionStatus.Verified && upload.SupersededByUploadId == null &&
                                  scope.OwnerUserId == upload.OwnerUserId && scope.Purpose == upload.Purpose
                              select new { scope.FileId, scope.TargetId, upload.RowVersion }).ToArrayAsync(ct);
        var proof = verified.Select(v => (v.FileId, v.TargetId, Convert.ToBase64String(v.RowVersion))).ToHashSet();
        return rows.Select(r =>
        {
            var p = r.point;
            var s = r.source;
            var photos = pins[p.Id];
            var link = links.GetValueOrDefault(p.Id);
            var matches = link is not null && link.link.ResultId == s.ResultId && link.link.RouteId == s.RouteId &&
                link.link.ReportId == p.ReportId && link.link.CaseId == p.CaseId;
            var version = Convert.ToBase64String(s.RowVersion) + "." + (matches ? Convert.ToBase64String(link!.link.RowVersion) : "-");
            var valid = (s.Kind == "FAST_TRACK" ? photos.Length is >= 6 and <= 10 : photos.Length is >= 3 and <= 5) && photos.All(e => proof.Contains((e.FileId, s.TaskId, e.UploadVersion))) &&
                photos.DistinctBy(e => e.FileId).Count() == photos.Length;
            var blocked = Convert.ToBase64String(r.ReportVersion) != p.ReportVersion ? "source_changed" :
                s.ResultId is null ? "missing_result" : s.State == "VERIFICATION_REQUIRED" ? "verification_required" :
                s.State is not ("ACCEPTED" or "TO_NORMAL") ? "pending_review" : !valid ? "missing_evidence" :
                link is not null && !matches ? "source_conflict" : null;
            return new B4FieldSource(p.Id, p.Id, p.CaseId, p.ReportId, s.RouteId, p.RoadSectionVersionId,
                s.ResultId.GetValueOrDefault(), s.TaskId, s.Outcome ?? "", s.Reason, matches ? link!.link.DefectId : null,
                version, valid ? photos.Select(e => new CaseVerificationEvidence(e.EvidenceId, e.FileId)).ToArray() : [],
                p.Latitude, p.Longitude, blocked, p.AccuracyMeters, s.Id);
        }).ToArray();
    }
}
