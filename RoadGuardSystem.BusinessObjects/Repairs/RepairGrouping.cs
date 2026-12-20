namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>Authoritative, versioned facts supplied by a project-scoped reader, never client-selected eligibility flags.</summary>
public sealed record RepairGroupingCandidate(Guid DefectId, Guid ProjectId, Guid PhysicalRoadId,
    Guid RouteVersionId, string? RoadPart, string? MethodCode, decimal? ChainageMeters,
    string Version, bool IsConfirmed, bool HasConflictingWork, bool IsUrgent, string? LocationVersion = null);

public sealed record RepairGroupingExclusion(Guid DefectId, string Reason);
public sealed record RepairGroupingSuggestion(Guid ProjectId, Guid PhysicalRoadId, Guid RouteVersionId,
    string RoadPart, string MethodCode, decimal FromMeters, decimal ToMeters,
    IReadOnlyList<RepairGroupingCandidate> Members);
public sealed record RepairGroupingResult(IReadOnlyList<RepairGroupingSuggestion> Suggestions,
    IReadOnlyList<RepairGroupingExclusion> Exclusions);

/// <summary>Suggestions only. The writer must lock and recheck each source/version/scope before reserving work.</summary>
public static class RepairGrouping
{
    public const decimal MaximumSpanMeters = 100m;
    private const int MaximumCandidates = 10000;

    public static RepairGroupingResult Suggest(IEnumerable<RepairGroupingCandidate> candidates)
    {
        ArgumentNullException.ThrowIfNull(candidates);
        var rows = candidates.Take(MaximumCandidates + 1).ToArray();
        if (rows.Length > MaximumCandidates || rows.Any(row => row is null || row.DefectId == Guid.Empty) ||
            rows.Select(row => row.DefectId).Distinct().Count() != rows.Length)
            throw new ArgumentException("Grouping requires bounded, distinct defect identities.", nameof(candidates));

        var exclusions = new List<RepairGroupingExclusion>();
        var eligible = new List<RepairGroupingCandidate>();
        foreach (var row in rows)
        {
            var reason = MissingReason(row);
            if (reason is not null) exclusions.Add(new(row.DefectId, reason));
            else eligible.Add(row with { RoadPart = row.RoadPart!.Trim(), MethodCode = row.MethodCode!.Trim() });
        }

        var suggestions = new List<RepairGroupingSuggestion>();
        var partitions = eligible.GroupBy(row => new
        {
            row.ProjectId,
            row.PhysicalRoadId,
            row.RouteVersionId,
            row.LocationVersion,
            row.RoadPart,
            row.MethodCode
        }).OrderBy(group => group.Key.ProjectId).ThenBy(group => group.Key.PhysicalRoadId)
            .ThenBy(group => group.Key.RouteVersionId).ThenBy(group => group.Key.RoadPart, StringComparer.Ordinal)
            .ThenBy(group => group.Key.MethodCode, StringComparer.Ordinal);
        foreach (var partition in partitions)
        {
            var ordered = partition.OrderBy(row => row.ChainageMeters).ThenBy(row => row.DefectId).ToArray();
            for (var first = 0; first < ordered.Length;)
            {
                var end = first + 1;
                while (end < ordered.Length && ordered[end].ChainageMeters!.Value - ordered[first].ChainageMeters!.Value <= MaximumSpanMeters)
                    end++;
                if (end - first < 2) exclusions.Add(new(ordered[first].DefectId, "SINGLE_ELIGIBLE_POINT"));
                else suggestions.Add(new(partition.Key.ProjectId, partition.Key.PhysicalRoadId, partition.Key.RouteVersionId,
                    partition.Key.RoadPart!, partition.Key.MethodCode!, ordered[first].ChainageMeters!.Value,
                    ordered[end - 1].ChainageMeters!.Value, Array.AsReadOnly(ordered[first..end])));
                first = end;
            }
        }
        return new(suggestions.AsReadOnly(), Array.AsReadOnly(exclusions.OrderBy(row => row.DefectId).ToArray()));
    }

    private static string? MissingReason(RepairGroupingCandidate row)
    {
        if (row.ProjectId == Guid.Empty || row.PhysicalRoadId == Guid.Empty || row.RouteVersionId == Guid.Empty)
            return "ROUTE_CONTEXT_MISSING";
        if (!row.IsConfirmed) return "SOURCE_NOT_CONFIRMED";
        if (row.IsUrgent) return "URGENT_SEPARATE_COORDINATION";
        if (row.HasConflictingWork) return "REPAIR_SCOPE_ALREADY_RESERVED";
        if (string.IsNullOrWhiteSpace(row.Version)) return "SOURCE_VERSION_MISSING";
        if (string.IsNullOrWhiteSpace(row.LocationVersion)) return "SOURCE_FRAME_MISSING";
        if (string.IsNullOrWhiteSpace(row.RoadPart)) return "ROAD_PART_MISSING";
        if (string.IsNullOrWhiteSpace(row.MethodCode)) return "REPAIR_METHOD_MISSING";
        if (row.RoadPart.Length > 200 || row.MethodCode.Length > 200) return "GROUPING_CONTEXT_INVALID";
        if (row.ChainageMeters is null or < 0 or > 9999999999999.999m ||
            row.ChainageMeters != decimal.Round(row.ChainageMeters.Value, 3)) return "CHAINAGE_UNAVAILABLE";
        return null;
    }
}
