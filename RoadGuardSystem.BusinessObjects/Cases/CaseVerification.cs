using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text.Json;

namespace RoadGuardSystem.BusinessObjects.Cases;

public sealed record CaseVerificationEvidence(Guid EvidenceId, Guid FileId);

public sealed record CaseVerificationSource(Guid SourceId, CaseVerificationMethod Method,
    Guid? TaskId, Guid? ResultId, string? Outcome, string? Reason, Guid? DefectId,
    IReadOnlyList<CaseVerificationEvidence> Evidence, string Version, string? BlockedReason = null);

public sealed record CaseVerificationPoint(Guid ReportId, Guid PointId, long Version,
    IReadOnlyList<CaseVerificationSource> Sources);

public sealed record ResolvedCasePoint(Guid ReportId, Guid PointId, IReadOnlyList<CaseVerificationSource> Sources,
    bool Ready, string? MissingReason, IReadOnlyList<Guid> DefectIds, IReadOnlyList<Guid> EvidenceIds);

public sealed record CaseVerificationReport(Guid ReportId, IReadOnlyList<ResolvedCasePoint> Points, bool Ready);

public sealed class CaseVerification
{
    private readonly bool _hasScope;

    public IReadOnlyList<CaseVerificationReport> Reports { get; }
    public int TotalPoints { get; }
    public int ReadyPoints { get; }
    public bool Ready { get; }
    public string Version { get; }
    public CaseConclusionOutcome SuggestedOutcome { get; }
    public IReadOnlyList<Guid> DefectIds { get; }
    public IReadOnlyList<Guid> EvidenceIds { get; }

    private CaseVerification(IReadOnlyList<CaseVerificationReport> reports, string version, bool hasScope)
    {
        _hasScope = hasScope;
        Reports = reports;
        Version = version;
        var points = reports.SelectMany(r => r.Points).ToArray();
        TotalPoints = points.Length;
        ReadyPoints = points.Count(p => p.Ready);
        Ready = reports.Count > 0 && reports.All(r => r.Ready);
        DefectIds = Ids(points.SelectMany(p => p.DefectIds));
        EvidenceIds = Ids(points.SelectMany(p => p.EvidenceIds));
        SuggestedOutcome = !Ready ? CaseConclusionOutcome.NeedsEvidence
            : DefectIds.Count == 0 ? CaseConclusionOutcome.NoDefect : CaseConclusionOutcome.Confirmed;
    }

    // The repository supplies all active reports and required points in the authorized case/route.
    // Each point revision is a complete snapshot. Only scoped, reviewed links and checked evidence
    // may be supplied as usable sources. BlockedReason carries assignment, round or review failures.
    public static CaseVerification Resolve(Guid caseId, Guid projectId, Guid routeId, string caseVersion,
        IEnumerable<Guid> reportIds, IEnumerable<CaseVerificationPoint> points)
    {
        if (caseId == Guid.Empty || projectId == Guid.Empty || routeId == Guid.Empty || string.IsNullOrWhiteSpace(caseVersion))
            return new CaseVerification([], string.Empty, hasScope: false);

        var active = reportIds.ToHashSet();
        var current = points.Where(p => active.Contains(p.ReportId))
            .GroupBy(p => (p.ReportId, p.PointId)).Select(Latest)
            .OrderBy(p => p.Point.ReportId).ThenBy(p => p.Point.PointId).ToArray();
        var sources = current.SelectMany(p => p.Point.Sources).ToArray();
        var sourceConflicts = Duplicates(sources.Select(s => s.SourceId));
        var resultConflicts = Duplicates(sources.Where(s => s.ResultId.HasValue).Select(s => s.ResultId!.Value));
        var evidenceConflicts = Duplicates(sources.SelectMany(s => s.Evidence).Select(e => e.EvidenceId));
        evidenceConflicts.UnionWith(sources.Select(s => s.SourceId));
        evidenceConflicts.UnionWith(sources.Where(s => s.ResultId.HasValue).Select(s => s.ResultId!.Value));
        evidenceConflicts.UnionWith(sources.SelectMany(s => s.Evidence).Select(e => e.FileId));
        evidenceConflicts.Remove(Guid.Empty);
        bool Reused(CaseVerificationSource source) =>
            sourceConflicts.Contains(source.SourceId) || resultConflicts.Contains(source.ResultId.GetValueOrDefault()) ||
            source.Evidence.Any(e => evidenceConflicts.Contains(e.EvidenceId));

        var byReport = current.Select(p => ResolvePoint(p.Point, p.Conflict || p.Point.Sources.Any(Reused)))
            .ToLookup(p => p.ReportId);
        var reports = active.Order().Select(id =>
        {
            var resolved = byReport[id].ToList().AsReadOnly();
            return new CaseVerificationReport(id, resolved, resolved.Count != 0 && resolved.All(p => p.Ready));
        }).ToList().AsReadOnly();
        var snapshot = JsonSerializer.SerializeToUtf8Bytes(new
        {
            caseId,
            projectId,
            routeId,
            caseVersion,
            reports = reports.Select(r => r.ReportId),
            current
        });
        return new CaseVerification(reports, Convert.ToBase64String(SHA256.HashData(snapshot)), hasScope: true);
    }

    private static HashSet<Guid> Duplicates(IEnumerable<Guid> ids) =>
        ids.Where(id => id != Guid.Empty).GroupBy(id => id).Where(g => g.Count() > 1).Select(g => g.Key).ToHashSet();

    private sealed record Revision(CaseVerificationPoint Point, bool Conflict);

    private static Revision Latest(IGrouping<(Guid ReportId, Guid PointId), CaseVerificationPoint> history)
    {
        var version = history.Max(p => p.Version);
        var latest = history.Where(p => p.Version == version).ToArray();
        var sources = latest.SelectMany(p => p.Sources).Select(s => s with
        {
            Evidence = s.Evidence.OrderBy(e => e.EvidenceId).ThenBy(e => e.FileId).ToList().AsReadOnly()
        }).OrderBy(s => s.SourceId).ThenBy(s => JsonSerializer.Serialize(s), StringComparer.Ordinal).ToList().AsReadOnly();
        return new(new(history.Key.ReportId, history.Key.PointId, version, sources), latest.Length != 1);
    }

    private static ResolvedCasePoint ResolvePoint(CaseVerificationPoint point, bool conflict)
    {
        var sources = point.Sources;
        if (point.PointId == Guid.Empty || point.ReportId == Guid.Empty)
            return new(point.ReportId, point.PointId, sources, false, "source_not_ready", [], []);
        if (conflict || sources.Any(s => s.Outcome == "CONFIRMED") && sources.Any(s => s.Outcome == "NO_DEFECT"))
            return new(point.ReportId, point.PointId, sources, false, "source_conflict", [], []);
        var checks = sources.Select(s => (Source: s, Reason: MissingReason(s))).ToArray();
        var reason = sources.Count == 0 ? "missing_result" : checks.FirstOrDefault(c => c.Reason is not null).Reason;
        var defects = Ids(checks.Where(c => c.Reason is null && c.Source.DefectId.HasValue)
            .Select(c => c.Source.DefectId!.Value));
        var evidence = Ids(checks.Where(c => c.Source.BlockedReason is null &&
                c.Reason is null or "needs_link" or "insufficient" or "missing_reason")
            .SelectMany(c => c.Source.Evidence).Select(e => e.EvidenceId));
        return new(point.ReportId, point.PointId, sources, reason is null, reason, defects, evidence);
    }

    private static string? MissingReason(CaseVerificationSource source)
    {
        if (source.BlockedReason is not null) return source.BlockedReason;
        if (source.SourceId == Guid.Empty || string.IsNullOrWhiteSpace(source.Version) ||
            source.Method is not (CaseVerificationMethod.Field or CaseVerificationMethod.ExistingEvidence))
            return "source_not_ready";
        if (source.Method == CaseVerificationMethod.Field)
        {
            if (source.TaskId.GetValueOrDefault() == Guid.Empty) return "source_not_ready";
            if (source.ResultId.GetValueOrDefault() == Guid.Empty) return "missing_result";
        }

        if (source.Evidence.Count == 0 || source.Evidence.Any(e => e.EvidenceId == Guid.Empty || e.FileId == Guid.Empty))
            return "missing_evidence";

        return source.Outcome switch
        {
            "CONFIRMED" => source.DefectId.GetValueOrDefault() == Guid.Empty ? "needs_link" : null,
            "NO_DEFECT" when source.DefectId.HasValue => "source_conflict",
            "NO_DEFECT" => string.IsNullOrWhiteSpace(source.Reason) ? "missing_reason" : null,
            "INSUFFICIENT" => "insufficient",
            _ => "source_not_ready"
        };
    }

    private static ReadOnlyCollection<Guid> Ids(IEnumerable<Guid> ids) =>
        ids.Distinct().Order().ToList().AsReadOnly();

    public bool Allows(CaseConclusionOutcome outcome, IReadOnlyCollection<Guid> defectIds,
        IReadOnlyCollection<Guid> evidenceIds)
    {
        var request = outcome == CaseConclusionOutcome.NeedsEvidence;
        return _hasScope && (request || Ready && outcome == SuggestedOutcome) &&
            Authorized(defectIds, DefectIds, request) && Authorized(evidenceIds, EvidenceIds, request);
    }

    private static bool Authorized(IReadOnlyCollection<Guid> submitted, IReadOnlyList<Guid> authorized, bool allowSubset)
    {
        var ids = submitted.ToHashSet();
        return ids.Count == submitted.Count && (allowSubset ? ids.IsSubsetOf(authorized) : ids.SetEquals(authorized));
    }
}
