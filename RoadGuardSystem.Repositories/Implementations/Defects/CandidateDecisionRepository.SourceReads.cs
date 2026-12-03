using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using NetTopologySuite.Geometries;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Defects;

public sealed partial class CandidateDecisionRepository
{
    private static readonly JsonSerializerOptions CaptureJson = new(JsonSerializerDefaults.Web);

    private IQueryable<HuyCaseReportLink> VisibleReports(Guid project) =>
        from link in db.Set<HuyCaseReportLink>().AsNoTracking()
        join incident in db.IncidentCases on link.CaseId equals incident.Id
        where link.EndedAt == null && incident.ProjectId == project
        select link;

    public async Task<SourceDecisionView?> CurrentBySourceAsync(Guid project, CandidateSourceKind kind, Guid source, CancellationToken ct)
    {
        var exists = kind == CandidateSourceKind.Report
            ? await VisibleReports(project).AnyAsync(x => x.ReportId == source, ct)
            : await (from detection in db.AIDetections
                     join job in db.ProcessingJobs on detection.ProcessingJobId equals job.Id
                     where job.ProjectId == project && detection.Id == source
                     select detection.Id).AnyAsync(ct);
        if (!exists) return null;

        var wireKind = kind == CandidateSourceKind.Report ? "REPORT" : "AI_DETECTION";
        var row = await (from head in db.Set<HuyCandidateSourceHead>().AsNoTracking()
                         join decision in db.SourceDecisions.AsNoTracking() on head.DecisionId equals decision.Id
                         where head.SourceKind == kind && head.SourceId == source && head.ProjectId == project && decision.ProjectId == project
                         select new { Decision = decision, Version = EF.Property<byte[]>(decision, "RowVersion") }).SingleOrDefaultAsync(ct);
        if (row is null) return new("UNDECIDED", wireKind, source);
        var saved = row.Decision;
        var target = await db.Set<HuyDefectSourceLink>().Where(x => x.ProjectId == project && x.DecisionId == saved.Id && x.EndedAt == null)
            .Select(x => (Guid?)x.DefectId).SingleOrDefaultAsync(ct);
        var response = Project(saved, row.Version, target);
        return new("DECIDED", wireKind, source, saved.Id, response.Decision, response.DefectId,
            saved.Reason, saved.DecidedByUserId, saved.DecidedAt, response.Version);
    }

    public async Task<DefectSourcePage?> SourcesAsync(Guid project, Guid id, int limit, int afterKind, Guid afterId, CancellationToken ct)
    {
        var defect = await db.Defects.AsNoTracking().Where(d => d.ProjectId == project && d.Id == id)
            .Select(d => new { d.Geometry, d.RoadSectionVersionId, d.SourceAIDetectionId }).SingleOrDefaultAsync(ct);
        if (defect is null) return null;
        var links = db.Set<HuyDefectSourceLink>().AsNoTracking();
        var scoped = links.Where(l => l.ProjectId == project && l.DefectId == id && l.EndedAt == null);
        var reports = from link in scoped
                      join current in VisibleReports(project) on link.ReportSourceId equals (Guid?)current.ReportId
                      select new { Kind = 1, Id = current.ReportId };
        var detections = from d in db.AIDetections
                         join j in db.ProcessingJobs on d.ProcessingJobId equals j.Id
                         where j.ProjectId == project && (scoped.Any(l => l.AIDetectionSourceId == d.Id) ||
                             d.Id == defect.SourceAIDetectionId && !links.Any(l => l.ProjectId == project && l.AIDetectionSourceId == d.Id))
                         select new { Kind = 2, Id = d.Id };
        var heads = await reports.Concat(detections)
            .Where(s => s.Kind > afterKind || s.Kind == afterKind && s.Id.CompareTo(afterId) > 0)
            .OrderBy(s => s.Kind).ThenBy(s => s.Id).Take(limit + 1).ToArrayAsync(ct);
        var page = heads.Take(limit).ToArray();
        var reportIds = page.Where(s => s.Kind == 1).Select(s => s.Id).ToArray();
        var reportRows = await db.Reports.AsNoTracking().AsSplitQuery().Where(r => reportIds.Contains(r.Id))
            .Include(r => r.OriginalEvidence).Include(r => r.Supplements).ThenInclude(s => s.Evidence).ToDictionaryAsync(r => r.Id, ct);
        var caseIds = await VisibleReports(project).Where(l => reportIds.Contains(l.ReportId)).ToDictionaryAsync(l => l.ReportId, l => l.CaseId, ct);
        var aiIds = page.Where(s => s.Kind == 2).Select(s => s.Id).ToArray();
        var ai = await (from d in db.AIDetections
                        join j in db.ProcessingJobs on d.ProcessingJobId equals j.Id
                        where j.ProjectId == project && aiIds.Contains(d.Id)
                        select new { d.Id, d.DefectTypeCode, j.Mode, JobId = j.Id }).ToDictionaryAsync(x => x.Id, ct);
        var items = page.Select(s => s.Kind == 1 ? ReportItem(reportRows[s.Id], caseIds[s.Id]) :
            new DefectSourceItem("AI_DETECTION", s.Id, DetectionId: s.Id, Description: ai[s.Id].DefectTypeCode,
                Evidence: [], JobId: ai[s.Id].JobId, Mode: ai[s.Id].Mode)).ToArray();

        var measurement = await (from link in db.FieldInspectionEvidenceLinks.AsNoTracking()
                                 join task in db.FieldInspectionTasks on link.TaskId equals task.Id
                                 where task.DefectId == id && task.ProjectId == project && link.ProjectId == project
                                 orderby link.TaskId, link.SubmissionId, link.Id
                                 select link).ToArrayAsync(ct);
        var evidence = measurement.Select(link =>
        {
            using var doc = JsonDocument.Parse(link.CaptureFactsJson);
            var declared = doc.RootElement.TryGetProperty("declared", out var raw)
                ? raw.Deserialize<FieldEvidenceDeclarationFact>(CaptureJson) : null;
            var loc = declared?.Coordinates;
            var gps = loc?.Latitude != null && loc.Longitude != null ? new SourceGps(loc.Source ?? "DEVICE_DECLARED", loc.Latitude, loc.Longitude, loc.AccuracyMeters) : null;
            return new SourceEvidence("MEASUREMENT_" + link.Purpose, link.FileId, link.Id, link.FileId is Guid file
                ? $"/api/v1/projects/{project}/field-inspection-tasks/{link.TaskId}/evidence/{file}/content" : null,
                declared?.CapturedAt, gps, TaskId: link.TaskId, SubmissionId: link.SubmissionId);
        }).ToArray();

        var geometry = defect.Geometry;
        var srid = geometry?.SRID;
        var profile = await (from native in db.Set<NativeRouteVersionFacts>()
                             join crs in db.Set<CrsProfileRevision>() on native.CrsProfileRevisionId equals crs.Id
                             where native.ProjectId == project && crs.ProjectId == project && native.RoadSectionVersionId == defect.RoadSectionVersionId && crs.SourceSrid == srid
                             select (Guid?)crs.Id).SingleOrDefaultAsync(ct);
        var standard = srid is 4326 or 32648 or 32649;
        var geographic = geometry is Point { IsEmpty: false } p && srid == 4326 &&
            p.X is >= -180 and <= 180 && p.Y is >= -90 and <= 90 ? new SourceGps("DEFECT_GEOMETRY", p.Y, p.X) : null;
        var location = new DefectLocation(geometry is null ? "UNKNOWN" : standard || profile.HasValue ? "AVAILABLE" : "CRS_UNRESOLVED",
            srid, geometry?.AsText(), standard ? $"EPSG:{srid}" : null, srid == 4326 ? "LONGITUDE_LATITUDE" : srid is 32648 or 32649 ? "EASTING_NORTHING" : null,
            srid == 4326 ? "degree" : srid is 32648 or 32649 ? "metre" : null,
            profile.HasValue ? $"/api/v1/projects/{project}/crs-profiles/{profile}" : null, geographic);
        var last = page.LastOrDefault();
        var next = heads.Length > limit && last != null ? $"{project:N}.{id:N}.{last.Kind}.{last.Id:N}" : null;
        return new(id, location, items, evidence, next);
    }

    private static DefectSourceItem ReportItem(Report report, Guid caseId)
    {
        SourceEvidence Picture(ReportEvidence e, string kind)
        {
            var loc = e.CaptureMetadata;
            var gps = loc?.Latitude is decimal lat && loc.Longitude is decimal lon ? new SourceGps(
                loc.LocationSource.ToString().ToUpperInvariant(), (double)lat, (double)lon, (double?)loc.AccuracyMeters) : null;
            return new(kind, e.FileId, e.Id, $"/api/v1/cases/{caseId}/reports/{report.Id}/evidence/{e.Id}/content",
                loc?.CapturedAt, gps, e.SupplementId);
        }
        var supplements = report.Supplements.OrderBy(s => s.ReceivedAt).ThenBy(s => s.Id).ToArray();
        var images = report.OriginalEvidence.OrderBy(e => e.Id).Select(e => Picture(e, "REPORT_ORIGINAL"))
            .Concat(supplements.SelectMany(s => s.Evidence.OrderBy(e => e.Id).Select(e => Picture(e, "REPORT_SUPPLEMENT")))).ToArray();
        return new("REPORT", report.Id, caseId, report.Id, Description: report.Description, ReceivedAt: report.ReceivedAt,
            Evidence: images, Supplements: supplements.Select(s => new SourceSupplement(s.Id, s.Description, s.ReceivedAt)).ToArray());
    }
}
