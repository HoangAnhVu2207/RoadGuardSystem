using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Candidates;
using RoadGuardSystem.BusinessObjects.Defects;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Repositories.Implementations.Cases;
using RoadGuardSystem.Repositories.Implementations.Defects;
using RoadGuardSystem.Repositories.Models.Huy01;

namespace RoadGuardSystem.Repositories.Implementations.Inspections;

public sealed partial class FieldInspectionWorkflowRepository
{
    private sealed record CrewMeasurementDefectStamp(Guid DefectId, Guid SectionVersionId, DefectStatus Status,
        string Code, CrewTaskPoint Point, string Severity, Guid[] PhotoFileIds);

    private async Task<(Dictionary<Guid, Defect> Rows, CrewTaskIssue[] Issues)> ReadMeasurementDefectsAsync(Guid project,
        CrewTaskRouteSnapshot route, Guid[] ids, DateTimeOffset now,
        IReadOnlyDictionary<Guid, CrewMeasurementDefectStamp>? stamp, CancellationToken ct)
    {
        var rows = await db.Defects.AsNoTracking().Where(d => d.ProjectId == project && ids.Contains(d.Id))
            .OrderBy(d => d.Id).ToDictionaryAsync(d => d.Id, ct);
        var sections = route.Sections.Select(s => s.RoadSectionVersionId).ToHashSet();
        var activeCodes = await CrewMeasurementScopeReader.ActiveCodesAsync(db, ct);
        var pending = await CrewMeasurementScopeReader.PendingReviewAsync(db, project, ids, ct);
        var issues = new List<CrewTaskIssue>();
        foreach (var id in ids)
        {
            if (!rows.TryGetValue(id, out var defect))
            {
                issues.Add(DefectIssue(id, stamp is null ? "out_of_scope" : "unavailable"));
                continue;
            }

            var section = defect.RoadSectionVersionId;
            if (stamp is null && (!section.HasValue || !sections.Contains(section.Value)))
            {
                issues.Add(DefectIssue(id, "out_of_scope"));
                continue;
            }

            var reason = CrewMeasurementEligibility.DefectStateReason(defect.Status) ??
                (stamp is not null && section != stamp[id].SectionVersionId ? "section_changed" :
                    CrewMeasurementScopeReader.BlockReason(defect, route, now, activeCodes, pending));
            if (reason == "type_not_measurable" && stamp is not null && defect.DefectTypeCode != stamp[id].Code)
                reason = "type_changed";
            if (reason is not null)
                issues.Add(DefectIssue(id, reason));
        }

        return (rows, issues.ToArray());
    }

    private async Task<ILookup<Guid, CrewTaskEvidence>> ReadScopedDefectEvidenceAsync(Guid project,
        CrewTaskRouteSnapshot route, Guid[] ids, bool includeAi, CancellationToken ct)
    {
        if (ids.Length == 0) return Array.Empty<(Guid Defect, CrewTaskEvidence Photo)>().ToLookup(p => p.Defect, p => p.Photo);

        var linkedReports = await db.SourceDecisions.AsNoTracking()
            .Where(d => d.ProjectId == project && d.TargetDefectId.HasValue && ids.Contains(d.TargetDefectId.Value) &&
                d.Source.Kind == CandidateSourceKind.Report &&
                !db.SourceDecisions.Any(next => next.SupersedesDecisionId == d.Id))
            .Select(d => new { DefectId = d.TargetDefectId!.Value, ReportId = d.Source.Id }).Distinct().ToArrayAsync(ct);
        var reportIds = linkedReports.Select(d => d.ReportId).Distinct().ToArray();
        var sourceReports = reportIds.Length == 0 ? [] : await db.Reports.AsNoTracking().AsSplitQuery().Include(r => r.OriginalEvidence)
            .Include(r => r.Supplements).ThenInclude(s => s.Evidence).Where(r => reportIds.Contains(r.Id)).ToArrayAsync(ct);
        var reportPhotos = from link in linkedReports
                           join report in sourceReports on link.ReportId equals report.Id
                           from e in report.OriginalEvidence.Concat(report.Supplements.SelectMany(s => s.Evidence))
                           where e.VerificationState == EvidenceVerificationState.Verified
                           select (link.DefectId, new CrewTaskEvidence(e.FileId, e.Id));

        IEnumerable<(Guid DefectId, CrewTaskEvidence Photo)> fieldPhotos = [];
        if (await ReporterVerificationPoint.IsAvailableAsync(db, ct))
        {
            var points = await db.Set<PointDefectLink>().AsNoTracking().Where(x => x.ProjectId == project &&
                x.RouteId == route.RouteId && ids.Contains(x.DefectId) && x.EndedAt == null)
                .Select(x => x.PointId).Distinct().ToArrayAsync(ct);
            if (points.Length != 0)
            {
                var sources = await B4FieldSources.ReadAsync(db, project, points, ct);
                fieldPhotos = sources.Where(s => s.BlockedReason is null && s.DefectId.HasValue && s.RouteId == route.RouteId)
                    .SelectMany(s => s.Evidence.Select(e => (s.DefectId!.Value, new CrewTaskEvidence(e.FileId, s.SourceId))));
            }
        }

        var sections = route.Sections.Select(s => s.RoadSectionVersionId).Distinct().ToArray();
        var frames = includeAi ? await CandidateDecisionRepository.AcceptedMissionFramesAsync(db, project, sections, ct) : [];
        return reportPhotos.Concat(fieldPhotos).Concat(frames.Where(f => ids.Contains(f.DefectId))
                .Select(f => (f.DefectId, new CrewTaskEvidence(f.FrameFileId, f.SourceId))))
            .OrderBy(p => p.Item2.FileId).ThenBy(p => p.Item2.SourceId).ToLookup(p => p.Item1, p => p.Item2);
    }

    private async Task RevalidateMeasurementScopeAsync(CrewTaskRow task, CrewTaskScope scope,
        CrewTaskRouteSnapshot route, DateTimeOffset now, CancellationToken ct)
    {
        var ids = scope.Defects.Select(d => d.DefectId).Order().ToArray();
        var stamp = scope.MeasurementStamp;
        if (ids.Length == 0 || stamp is null || !ids.SequenceEqual(stamp.Select(d => d.DefectId).Order()))
            throw new CrewTaskValidation(409, "task_scope_changed", [new("task", "taskId", "snapshot_outdated")]);

        var byId = stamp.ToDictionary(d => d.DefectId);
        var (rows, blocked) = await ReadMeasurementDefectsAsync(task.ProjectId, route, ids, now, byId, ct);
        var blockedById = blocked.ToDictionary(issue => issue.DefectId!.Value);
        var remaining = ids.Where(id => !blockedById.ContainsKey(id)).ToArray();
        var photos = await ReadScopedDefectEvidenceAsync(task.ProjectId, route, remaining, includeAi: true, ct);
        var issues = new List<CrewTaskIssue>();
        foreach (var id in ids)
        {
            if (blockedById.TryGetValue(id, out var issue))
            {
                issues.Add(issue);
                continue;
            }

            var current = rows[id];
            var expected = byId[id];
            if (CrewMeasurementScopeReader.Point(current) != expected.Point) issues.Add(DefectIssue(id, "point_changed"));
            if (current.DefectTypeCode != expected.Code) issues.Add(DefectIssue(id, "type_changed"));
            if (!string.Equals(current.Severity.ToString(), expected.Severity, StringComparison.OrdinalIgnoreCase)) issues.Add(DefectIssue(id, "severity_changed"));
            if (!photos[id].Select(e => e.FileId).ToHashSet().SetEquals(expected.PhotoFileIds))
                issues.Add(DefectIssue(id, "evidence_changed"));
        }

        if (issues.Count != 0) throw new CrewTaskValidation(409, "task_scope_changed", issues.ToArray());
    }

    private static CrewTaskIssue DefectIssue(Guid id, string reason) => new("defects", reason switch
    {
        "invalid_point" or "point_changed" => "point",
        "type_changed" or "type_not_measurable" => "code",
        "severity_changed" => "severity",
        "evidence_changed" => "photoFileIds",
        _ => "defectIds"
    }, reason, id);
}
