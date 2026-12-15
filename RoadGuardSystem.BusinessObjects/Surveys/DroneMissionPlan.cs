namespace RoadGuardSystem.BusinessObjects.Surveys;

public sealed record DronePlanSection(Guid SectionId, Guid SectionVersionId, DroneInterval Range);
public sealed record DroneRequiredCell(Guid SectionId, Guid SectionVersionId, Guid SegmentId, string StripId, DroneInterval Range);
public sealed record DroneLegPlan(Guid LegId, string StripId, DroneInterval Range);

public sealed record DronePlanIssue(string Code, Guid? SectionId = null, Guid? LegId = null,
    string? StripId = null, DroneInterval? Range = null);

public sealed record DronePlanValidation(IReadOnlyList<DronePlanIssue> Errors)
{
    public bool IsValid => Errors.Count == 0;
}

public static class DroneMissionPlan
{
    private const decimal MaximumLegLengthM = 3000m;

    public static DronePlanValidation ValidatePlan(IReadOnlyList<DronePlanSection> sections,
        IReadOnlyList<DroneRequiredCell> required, IReadOnlyList<DroneLegPlan> legs)
    {
        var errors = new List<DronePlanIssue>();
        var validSections = ValidateSections(sections, errors);
        var validCells = ValidateCells(required, validSections, errors);
        ValidateLegs(legs, validCells, errors);
        return new(errors);
    }

    public static DroneRequiredCell? CellAt(IReadOnlyList<DroneRequiredCell> required, string stripId, decimal measureM)
    {
        if (required.Count == 0) return null;
        var lastMeasure = required.Max(cell => cell.Range.ToM);
        return required.FirstOrDefault(cell => cell.StripId == stripId && cell.Range.FromM <= measureM &&
            (measureM < cell.Range.ToM || measureM == lastMeasure && measureM == cell.Range.ToM));
    }

    private static Dictionary<Guid, DronePlanSection> ValidateSections(IReadOnlyList<DronePlanSection> sections,
        List<DronePlanIssue> errors)
    {
        if (sections.Count == 0) errors.Add(new("missing_sections"));
        var valid = new Dictionary<Guid, DronePlanSection>();
        var end = 0m;
        foreach (var section in sections.OrderBy(section => section.Range.FromM))
        {
            if (section.SectionId == Guid.Empty || section.SectionVersionId == Guid.Empty || !section.Range.IsValid ||
                !valid.TryAdd(section.SectionId, section))
            {
                errors.Add(new("invalid_section", section.SectionId, Range: section.Range));
                continue;
            }
            if (section.Range.FromM != end)
                errors.Add(new("section_gap_or_overlap", section.SectionId, Range: section.Range));
            end = section.Range.ToM;
        }
        return valid;
    }

    private static DroneRequiredCell[] ValidateCells(IReadOnlyList<DroneRequiredCell> required,
        Dictionary<Guid, DronePlanSection> sections, List<DronePlanIssue> errors)
    {
        var valid = new List<DroneRequiredCell>();
        foreach (var cell in required)
        {
            if (cell.SegmentId == Guid.Empty || string.IsNullOrWhiteSpace(cell.StripId) || !cell.Range.IsValid ||
                !sections.TryGetValue(cell.SectionId, out var section) || section.SectionVersionId != cell.SectionVersionId ||
                cell.Range.Intersect(section.Range) != cell.Range)
            {
                errors.Add(new("invalid_required_cell", cell.SectionId, StripId: cell.StripId, Range: cell.Range));
                continue;
            }
            valid.Add(cell);
        }

        var bySection = valid.ToLookup(cell => cell.SectionId);
        foreach (var section in sections.Values)
        {
            var cells = bySection[section.SectionId].ToArray();
            var ranges = DroneCoverage.Union(cells.Select(cell => cell.Range));
            foreach (var missing in DroneCoverage.Subtract(section.Range, ranges))
                errors.Add(new("missing_required_strip", section.SectionId, Range: missing));

            var segmentExtents = cells.GroupBy(cell => cell.SegmentId)
                .Select(group => DroneCoverage.Union(group.Select(cell => cell.Range))).ToArray();
            if (segmentExtents.Any(ranges => ranges.Count != 1) || Overlap(segmentExtents.SelectMany(ranges => ranges)) ||
                cells.GroupBy(cell => (cell.SegmentId, cell.StripId)).Any(group => Overlap(group.Select(cell => cell.Range))))
                errors.Add(new("conflicting_required_cells", section.SectionId));
        }
        return valid.ToArray();
    }

    private static void ValidateLegs(IReadOnlyList<DroneLegPlan> legs, DroneRequiredCell[] required,
        List<DronePlanIssue> errors)
    {
        var requiredByStrip = required.GroupBy(cell => cell.StripId)
            .ToDictionary(group => group.Key, group => DroneCoverage.Union(group.Select(cell => cell.Range)), StringComparer.Ordinal);

        var ids = new HashSet<Guid>();
        var usable = new List<DroneLegPlan>();
        foreach (var leg in legs)
        {
            if (!ids.Add(leg.LegId))
                errors.Add(new("duplicate_leg_id", LegId: leg.LegId));
            if (leg.LegId == Guid.Empty || string.IsNullOrWhiteSpace(leg.StripId) || !leg.Range.IsValid)
            {
                errors.Add(new("invalid_leg", LegId: leg.LegId, StripId: leg.StripId, Range: leg.Range));
                continue;
            }
            if (leg.Range.LengthM > MaximumLegLengthM)
            {
                errors.Add(new("leg_too_long", LegId: leg.LegId, StripId: leg.StripId, Range: leg.Range));
                continue;
            }
            if (!requiredByStrip.TryGetValue(leg.StripId, out var ranges) ||
                DroneCoverage.Subtract(leg.Range, ranges).Any())
            {
                errors.Add(new("leg_outside_strip", LegId: leg.LegId, StripId: leg.StripId, Range: leg.Range));
                continue;
            }
            usable.Add(leg);
        }

        var usableByStrip = usable.ToLookup(leg => leg.StripId, StringComparer.Ordinal);
        foreach (var group in required.GroupBy(cell => cell.StripId, StringComparer.Ordinal))
        {
            var assigned = usableByStrip[group.Key].ToArray();
            var union = DroneCoverage.Union(assigned.Select(leg => leg.Range));
            foreach (var cell in group)
                foreach (var missing in DroneCoverage.Subtract(cell.Range, union))
                    errors.Add(new("unassigned_required_interval", cell.SectionId, StripId: cell.StripId, Range: missing));

            var exclusive = LegsWithExclusiveWork(assigned);
            foreach (var leg in assigned.Where(leg => !exclusive.Contains(leg.LegId)))
                errors.Add(new("redundant_leg", LegId: leg.LegId, StripId: leg.StripId, Range: leg.Range));
        }
    }

    private static HashSet<Guid> LegsWithExclusiveWork(DroneLegPlan[] legs)
    {
        var events = legs.SelectMany((leg, index) => new[]
        {
            (At: leg.Range.FromM, Index: index, Starts: true),
            (At: leg.Range.ToM, Index: index, Starts: false)
        }).GroupBy(edge => edge.At).OrderBy(group => group.Key);

        var active = new HashSet<int>();
        var exclusive = new HashSet<Guid>();
        foreach (var group in events)
        {
            // Until this boundary, any single active leg was the only assignment in that interval.
            if (active.Count == 1) exclusive.Add(legs[active.Single()].LegId);
            foreach (var edge in group)
            {
                if (edge.Starts) active.Add(edge.Index);
                else active.Remove(edge.Index);
            }
        }
        return exclusive;
    }

    private static bool Overlap(IEnumerable<DroneInterval> ranges)
    {
        var end = 0m;
        foreach (var range in ranges.OrderBy(interval => interval.FromM))
        {
            if (range.FromM < end) return true;
            end = range.ToM;
        }
        return false;
    }
}
