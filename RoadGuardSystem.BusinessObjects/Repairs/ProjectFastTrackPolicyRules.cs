using System.Globalization;
using RoadGuardSystem.BusinessObjects.Catalogs;

namespace RoadGuardSystem.BusinessObjects.Repairs;

// This evaluator uses the version pinned to the task. Callers enforce scope, assignment and the execution window.
public static class ProjectFastTrackPolicyRules
{
    public static string[] MissingCodes(IEnumerable<string> codes)
    {
        var provided = codes.ToHashSet(StringComparer.Ordinal);
        return FixedDefectCatalog.Codes.Where(code => !provided.Contains(code)).ToArray();
    }

    public static string? ValidateDraft(ProjectFastTrackPolicyDefinition request)
    {
        if (request.Rules is null || request.Rules.Count != FixedDefectCatalog.Codes.Count ||
            request.Rules.Any(rule => rule is null) || MissingCodes(request.Rules.Select(rule => rule.Code)).Length > 0 ||
            request.Methods is null)
            return "invalid_policy";

        var methods = new HashSet<string>(StringComparer.Ordinal);
        foreach (var method in request.Methods)
        {
            if (method is null || !ValidIdentifier(method.Ref) || string.IsNullOrWhiteSpace(method.Text) || !methods.Add(method.Ref))
                return "invalid_policy";
        }

        return request.Rules.All(rule => ValidRule(rule, methods)) ? null : "invalid_policy";
    }

    public static string? ValidateForPublication(ProjectFastTrackPolicyDefinition request, IEnumerable<string> activeCatalogCodes)
    {
        if (!FixedDefectCatalog.IsComplete(activeCatalogCodes))
            return "catalog_mismatch";

        if (request.Rules is null ||
            MissingCodes(request.Rules.Where(rule => rule is not null).Select(rule => rule.Code)).Length > 0)
            return "policy_incomplete";

        return ValidateDraft(request);
    }

    public static ProjectFastTrackEvaluation Evaluate(ProjectFastTrackPolicyRevision revision, string code,
        ProjectFastTrackMeasurements measurements)
    {
        var matching = revision.Rules.Where(rule => rule is not null && rule.Code == code).ToArray();
        if (matching.Length != 1)
            return new(false, "RULE_UNAVAILABLE");

        var rule = matching[0];
        if (rule.Mode != "CONDITIONAL" ||
            !ValidRule(rule, revision.Methods.Where(method => method is not null && !string.IsNullOrWhiteSpace(method.Text))
                .Select(method => method.Ref).ToHashSet(StringComparer.Ordinal)))
            return new(false, "RULE_UNAVAILABLE");

        return code == "POTHOLE" ? EvaluatePothole(rule, measurements) : EvaluateCrack(rule, measurements);
    }

    private static bool ValidRule(ProjectFastTrackPolicyRule rule, HashSet<string> methods)
    {
        if (rule.Mode != "CONDITIONAL")
        {
            if (!CanUseModeWithoutFastTrack(rule.Code, rule.Mode))
                return false;

            return rule.MaxOpeningMmExclusive is null && rule.CheckIds is null && rule.MethodRef is null &&
                rule.MaxLengthMm is null && rule.MaxWidthMm is null && rule.MaxDepthMm is null && rule.MaxVolumeM3 is null;
        }

        if (rule.MethodRef is null || !methods.Contains(rule.MethodRef) ||
            rule.CheckIds is not { Count: > 0 } checks || !checks.All(ValidIdentifier) ||
            !checks.Contains("SAFE", StringComparer.Ordinal) || checks.Distinct(StringComparer.Ordinal).Count() != checks.Count)
            return false;

        return rule.Code switch
        {
            "POTHOLE" => rule.MaxOpeningMmExclusive is null &&
                rule.MaxLengthMm is > 0 && rule.MaxWidthMm is > 0 && rule.MaxDepthMm is > 0 &&
                TryPositiveDecimal(rule.MaxVolumeM3, 9, out _),
            "LONGITUDINAL_CRACK" or "TRANSVERSE_CRACK" => rule.MaxLengthMm is null && rule.MaxWidthMm is null &&
                rule.MaxDepthMm is null && rule.MaxVolumeM3 is null && TryPositiveDecimal(rule.MaxOpeningMmExclusive, 28, out _),
            _ => false
        };
    }

    private static bool CanUseModeWithoutFastTrack(string code, string mode) => code switch
    {
        "REPAIR_PATCH" => mode == "OBSERVE",
        "ALLIGATOR_CRACK" or "OBLIQUE_CRACK" => mode == "NORMAL_ONLY",
        "LONGITUDINAL_CRACK" or "POTHOLE" or "TRANSVERSE_CRACK" => mode is "NORMAL_ONLY" or "OBSERVE",
        _ => false
    };

    private static ProjectFastTrackEvaluation EvaluatePothole(ProjectFastTrackPolicyRule rule, ProjectFastTrackMeasurements measurements)
    {
        if (measurements.LengthMm is not > 0 || measurements.WidthMm is not > 0 || measurements.DepthMm is not > 0 ||
            measurements.LengthMm < measurements.WidthMm)
            return new(false, "INPUT");

        // Three positive Int32 factors fit in decimal exactly. Moving the decimal point preserves all nine fractional digits.
        var volume = PotholeVolume(measurements.LengthMm.Value, measurements.WidthMm.Value, measurements.DepthMm.Value);
        var volumeText = FormatPotholeVolume(volume);

        if (measurements.VolumeM3 is not null &&
            (!TryPositiveDecimal(measurements.VolumeM3, 9, out var suppliedVolume) || suppliedVolume != volume))
            return new(false, "VOLUME_MISMATCH", volumeText);

        if (measurements.LengthMm > rule.MaxLengthMm)
            return new(false, "LENGTH", volumeText);
        if (measurements.WidthMm > rule.MaxWidthMm)
            return new(false, "WIDTH", volumeText);
        if (measurements.DepthMm > rule.MaxDepthMm)
            return new(false, "DEPTH", volumeText);
        if (!TryPositiveDecimal(rule.MaxVolumeM3, 9, out var limit) || volume > limit)
            return new(false, "VOLUME", volumeText);

        return ChecklistPasses(rule, measurements) ? new(true, "PASS", volumeText) : new(false, "CHECKLIST", volumeText);
    }

    private static ProjectFastTrackEvaluation EvaluateCrack(ProjectFastTrackPolicyRule rule, ProjectFastTrackMeasurements measurements)
    {
        if (!TryPositiveDecimal(measurements.LengthM, 28, out _) || !TryPositiveDecimal(measurements.MaxOpeningMm, 28, out var opening))
            return new(false, "INPUT");
        if (!TryPositiveDecimal(rule.MaxOpeningMmExclusive, 28, out var maximum) || opening >= maximum)
            return new(false, "OPENING");
        return ChecklistPasses(rule, measurements) ? new(true, "PASS") : new(false, "CHECKLIST");
    }

    private static bool ChecklistPasses(ProjectFastTrackPolicyRule rule, ProjectFastTrackMeasurements measurements)
        => measurements.Checklist is not null && rule.CheckIds!.All(id =>
            measurements.Checklist.TryGetValue(id, out var answer) && answer is true);

    private static bool ValidIdentifier(string? value) => !string.IsNullOrWhiteSpace(value) && value == value.Trim();

    internal static decimal PotholeVolume(int length, int width, int depth) =>
        (decimal)length * width * depth / 1_000_000_000m;

    internal static string FormatPotholeVolume(decimal volume) => volume.ToString("F9", CultureInfo.InvariantCulture);

    internal static bool TryPositiveDecimal(string? value, int maxScale, out decimal result)
    {
        result = 0;
        if (string.IsNullOrEmpty(value))
            return false;

        var point = value.IndexOf('.');
        if (point == 0 || point == value.Length - 1 || (point >= 0 && value.Length - point - 1 > maxScale))
            return false;

        for (var index = 0; index < value.Length; index++)
        {
            if (index != point && value[index] is < '0' or > '9')
                return false;
        }

        // Decimal parsing may otherwise round inputs with more significant digits than it can hold.
        var digits = value.AsSpan().TrimStart('0');
        var digitCount = digits.Length - (digits.Contains('.') ? 1 : 0);
        return digitCount <= 28 && decimal.TryParse(value, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out result) &&
            result > 0;
    }
}
