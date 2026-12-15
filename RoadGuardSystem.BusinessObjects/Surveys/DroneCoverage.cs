namespace RoadGuardSystem.BusinessObjects.Surveys;

/// <summary>An interval in the pinned route measure, inclusive at the start and exclusive at the end.</summary>
public readonly record struct DroneInterval(decimal FromM, decimal ToM)
{
    public decimal LengthM => ToM - FromM;

    internal bool IsValid => FromM >= 0 && FromM < ToM;

    internal DroneInterval Intersect(DroneInterval other) =>
        new(Math.Max(FromM, other.FromM), Math.Min(ToM, other.ToM));
}

public sealed record DroneWidthProof(DroneRequiredCell Cell, DroneInterval Range);

/// <summary>The caller resolves the current, GPS-valid and quality-valid clip revisions before calculating coverage.</summary>
public sealed record DroneClipEvidence(Guid LegId, Guid ClipId, IReadOnlyList<DroneInterval> Flown,
    IReadOnlyList<DroneWidthProof> WidthProofs);

public sealed record DronePendingWidth(Guid ClipId, DroneRequiredCell Cell, DroneInterval Range);

public sealed record DroneCellCoverage(DroneRequiredCell Cell, IReadOnlyList<DroneInterval> Covered,
    IReadOnlyList<DroneInterval> Missing, IReadOnlyList<DroneInterval> PendingWidth)
{
    public decimal CoveredM => Covered.Sum(range => range.LengthM);
}

public sealed record DroneCoverageResult(decimal RequiredM, decimal CoveredM, decimal RoadCoveredM, decimal RoadWidthCoveredM,
    IReadOnlyList<DroneCellCoverage> Cells, IReadOnlyList<Guid> MissingLegIds, IReadOnlyList<DronePendingWidth> PendingWidth)
{
    public bool Complete => Cells.Count > 0 && MissingLegIds.Count == 0 &&
        Cells.All(cell => cell.Missing.Count == 0 && cell.PendingWidth.Count == 0);
}

public static class DroneCoverage
{
    public static DroneCoverageResult Calculate(IReadOnlyList<DroneRequiredCell> required, IReadOnlyList<DroneLegPlan> legs,
        IReadOnlyList<DroneClipEvidence> currentEvidence)
    {
        var legClip = CurrentClips(legs, currentEvidence);
        var pending = new List<DronePendingWidth>();
        var cells = required.Select(cell => CalculateCell(cell, legClip.Values, pending)).ToArray();
        var roadM = Union(required.Select(cell => cell.Range)).Sum(range => range.LengthM);
        var missingGps = Union(cells.SelectMany(cell => cell.Missing));
        var missingWidth = Union(missingGps.Concat(cells.SelectMany(cell => cell.PendingWidth)));

        return new(required.Sum(cell => cell.Range.LengthM), cells.Sum(cell => cell.CoveredM),
            roadM - missingGps.Sum(range => range.LengthM), roadM - missingWidth.Sum(range => range.LengthM),
            cells, legs.Where(leg => !legClip.ContainsKey(leg.LegId)).Select(leg => leg.LegId).ToArray(), pending);
    }

    public static IReadOnlyList<DroneInterval> Union(IEnumerable<DroneInterval> intervals)
    {
        var merged = new List<DroneInterval>();
        foreach (var interval in intervals.Where(range => range.IsValid).OrderBy(range => range.FromM))
        {
            if (merged.Count == 0 || interval.FromM > merged[^1].ToM)
                merged.Add(interval);
            else if (interval.ToM > merged[^1].ToM)
                merged[^1] = merged[^1] with { ToM = interval.ToM };
        }
        return merged;
    }

    public static IEnumerable<DroneInterval> Subtract(DroneInterval interval, IReadOnlyList<DroneInterval> sortedUnion)
    {
        var from = interval.FromM;
        foreach (var covered in sortedUnion)
        {
            if (covered.ToM <= from) continue;
            if (covered.FromM >= interval.ToM) break;
            if (covered.FromM > from) yield return new(from, covered.FromM);
            from = covered.ToM;
        }
        if (from < interval.ToM) yield return new(from, interval.ToM);
    }

    private static Dictionary<Guid, LegClip> CurrentClips(IReadOnlyList<DroneLegPlan> legs,
        IReadOnlyList<DroneClipEvidence> evidence)
    {
        var validLegIds = legs.Select(leg => leg.LegId).ToHashSet();
        var validSources = evidence.Where(clip => clip.ClipId != Guid.Empty && validLegIds.Contains(clip.LegId)).ToArray();

        // Different current heads for one leg or reuse of a clip across legs are inconsistent inputs.
        var reused = validSources.GroupBy(clip => clip.ClipId)
            .Where(group => group.Select(clip => clip.LegId).Distinct().Skip(1).Any())
            .Select(group => group.Key).ToHashSet();
        var byLeg = validSources.GroupBy(clip => clip.LegId)
            .Where(group => group.All(clip => clip.ClipId == group.First().ClipId && !reused.Contains(clip.ClipId)))
            .ToDictionary(group => group.Key, group => group.ToArray());

        var current = new Dictionary<Guid, LegClip>();
        foreach (var leg in legs)
        {
            if (!byLeg.TryGetValue(leg.LegId, out var clips)) continue;
            var flown = Union(clips.SelectMany(clip => clip.Flown).Select(range => range.Intersect(leg.Range)));
            var widthProofs = clips.SelectMany(clip => clip.WidthProofs).ToLookup(proof => proof.Cell);
            current.Add(leg.LegId, new(leg.StripId, clips[0].ClipId, flown, widthProofs));
        }
        return current;
    }

    private static DroneCellCoverage CalculateCell(DroneRequiredCell cell, IEnumerable<LegClip> clips,
        List<DronePendingWidth> pending)
    {
        var flown = new List<(Guid ClipId, DroneInterval Range)>();
        var width = new List<DroneInterval>();
        foreach (var clip in clips.Where(clip => clip.StripId == cell.StripId))
        {
            foreach (var range in clip.Flown)
            {
                var withinCell = range.Intersect(cell.Range);
                if (!withinCell.IsValid) continue;
                flown.Add((clip.ClipId, withinCell));
                width.AddRange(clip.WidthProofs[cell].Select(proof => proof.Range.Intersect(withinCell)));
            }
        }

        var provenWidth = Union(width);
        var gps = Union(flown.Select(piece => piece.Range));
        foreach (var piece in flown)
            pending.AddRange(Subtract(piece.Range, provenWidth).Select(range => new DronePendingWidth(piece.ClipId, cell, range)));
        return new(cell, gps, Subtract(cell.Range, gps).ToArray(),
            gps.SelectMany(range => Subtract(range, provenWidth)).ToArray());
    }

    private sealed record LegClip(string StripId, Guid ClipId, IReadOnlyList<DroneInterval> Flown,
        ILookup<DroneRequiredCell, DroneWidthProof> WidthProofs);
}
