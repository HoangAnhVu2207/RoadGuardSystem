namespace RoadGuardSystem.BusinessObjects.Catalogs;

public static class FixedDefectCatalog
{
    public static IReadOnlyList<string> Codes { get; } = Array.AsReadOnly<string>(
        ["ALLIGATOR_CRACK", "LONGITUDINAL_CRACK", "OBLIQUE_CRACK", "POTHOLE", "REPAIR_PATCH", "TRANSVERSE_CRACK"]);

    public static bool Contains(string code) => Codes.Contains(code, StringComparer.Ordinal);

    public static bool IsComplete(IEnumerable<string> activeCodes)
        => Codes.All(activeCodes.ToHashSet(StringComparer.Ordinal).Contains);
}
