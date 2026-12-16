using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.Inspections;

public static class CrewMeasurementRules
{
    public static CrewMeasurementRule[] VersionOne() =>
    [
        new("ALLIGATOR_CRACK", ["areaM2"], new Dictionary<string, string> { ["areaM2"] = "m2" }, 1),
        LinearCrack("LONGITUDINAL_CRACK"),
        LinearCrack("OBLIQUE_CRACK"),
        new("POTHOLE", ["lengthMm", "widthMm", "depthMm"],
            new Dictionary<string, string> { ["lengthMm"] = "mm", ["widthMm"] = "mm", ["depthMm"] = "mm", ["volumeM3"] = "m3" }, 1),
        new("REPAIR_PATCH", [], new Dictionary<string, string>(), 1),
        LinearCrack("TRANSVERSE_CRACK")
    ];

    private static CrewMeasurementRule LinearCrack(string code) =>
        new(code, ["lengthM", "maxOpeningMm"], new Dictionary<string, string> { ["lengthM"] = "m", ["maxOpeningMm"] = "mm" }, 1);

    public static (ProjectFastTrackMeasurements? Measurements, CrewResultIssue[] Issues) Validate(
        CrewMeasurementRule rule, ProjectFastTrackMeasurements? supplied)
    {
        if (rule.RuleVersion != 1)
            return (null, [new("measurements", "ruleVersion", "unsupported")]);
        if (rule.Code == "REPAIR_PATCH")
            return (null, []);

        var issues = new List<CrewResultIssue>();
        foreach (var field in rule.RequiredFields)
        {
            var reason = field switch
            {
                "lengthMm" => IntegerIssue(supplied?.LengthMm),
                "widthMm" => IntegerIssue(supplied?.WidthMm),
                "depthMm" => IntegerIssue(supplied?.DepthMm),
                "lengthM" => DecimalIssue(supplied?.LengthM, 28),
                "maxOpeningMm" => DecimalIssue(supplied?.MaxOpeningMm, 28),
                "areaM2" => DecimalIssue(supplied?.AreaM2, 28),
                _ => "unsupported"
            };
            if (reason is not null) issues.Add(new("measurements", field, reason));
        }

        if (issues.Count != 0)
            return (null, issues.ToArray());
        if (rule.Code != "POTHOLE")
        {
            if (supplied?.VolumeM3 is not null)
                return (null, [new("measurements", "volumeM3", "not_applicable")]);
            return (supplied, []);
        }
        if (supplied?.LengthMm is not int length || supplied.WidthMm is not int width || supplied.DepthMm is not int depth)
            return (null, [new("measurements", "ruleVersion", "unsupported")]);
        if (length < width)
            return (null, [new("measurements", "lengthMm", "less_than_width")]);

        var volume = ProjectFastTrackPolicyRules.PotholeVolume(length, width, depth);
        if (supplied.VolumeM3 is not null)
        {
            var formatIssue = DecimalIssue(supplied.VolumeM3, 9);
            if (formatIssue is not null)
                return (null, [new("measurements", "volumeM3", formatIssue)]);
            if (!ProjectFastTrackPolicyRules.TryPositiveDecimal(supplied.VolumeM3, 9, out var provided) || provided != volume)
                return (null, [new("measurements", "volumeM3", "volume_mismatch")]);
        }

        return (supplied with { VolumeM3 = ProjectFastTrackPolicyRules.FormatPotholeVolume(volume) }, []);
    }

    private static string? IntegerIssue(int? value) => value switch
    {
        null => "required",
        <= 0 => "positive_required",
        _ => null
    };

    private static string? DecimalIssue(string? value, int maxScale) => value is null ? "required" :
        ProjectFastTrackPolicyRules.TryPositiveDecimal(value, maxScale, out _) ? null : "invalid_format";
}
