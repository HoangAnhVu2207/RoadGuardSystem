namespace RoadGuardSystem.BusinessObjects.Repairs;

/// <summary>Policy-point evaluation only. Historical grant/repair evaluators remain unchanged.</summary>
public sealed record PolicyPointMeasurement(string Code, decimal? Value, string Unit);
public sealed record PolicyPointRuleResult(string Code, decimal? Observed, string Unit, decimal Minimum,
    decimal Maximum, string Result);
public sealed record PolicyPointEvaluation(string MeasurementReadiness, string FastTrackDisposition,
    IReadOnlyList<PolicyPointRuleResult> Rules, IReadOnlyList<string> ReasonCodes)
{
    public bool Eligible => MeasurementReadiness == "READY" && FastTrackDisposition == "ELIGIBLE";
}
public static class FieldPolicyPointRules
{
    public const string MeasureOnly = "MEASURE_ONLY";
    public const string ConditionalRepair = "POLICY_CONDITIONAL_REPAIR";
    public const string AssignedDefect = "ASSIGNED_DEFECT";
    public const string DiscoveredSource = "DISCOVERED_SOURCE";

    public static bool ValidMode(string mode) => mode is MeasureOnly or ConditionalRepair;

    public static PolicyPointEvaluation Evaluate(IReadOnlyList<RepairMeasurementRule> measurementSchema,
        IReadOnlyList<PolicyPointMeasurement> measurements, IReadOnlyList<RepairMeasurementRule>? policyRules,
        IReadOnlyList<string> requiredStops, IReadOnlyDictionary<string, bool?> stops)
    {
        ArgumentNullException.ThrowIfNull(measurementSchema);
        ArgumentNullException.ThrowIfNull(measurements);
        ArgumentNullException.ThrowIfNull(requiredStops);
        ArgumentNullException.ThrowIfNull(stops);
        if (measurementSchema.Count == 0 || !ValidRules(measurementSchema) ||
            policyRules is not null && (policyRules.Count == 0 || !ValidRules(policyRules)))
            return Result("CONFIGURATION_BLOCKED", "BLOCKED", [], ["MEASUREMENT_SCHEMA_UNAVAILABLE"]);
        if (measurements.Any(x => x is null || string.IsNullOrWhiteSpace(x.Code)) ||
            measurements.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() != measurements.Count ||
            measurements.Any(x => !measurementSchema.Any(rule => rule.Code == x.Code)))
            return Result("NEEDS_SUPPLEMENT", "BLOCKED", [], ["MEASUREMENT_DUPLICATE_OR_INVALID"]);
        var reasons = new List<string>();
        var results = new List<PolicyPointRuleResult>();
        foreach (var rule in measurementSchema)
        {
            var observed = measurements.SingleOrDefault(x => x.Code == rule.Code);
            var normalized = Normalize(observed, rule.Unit);
            var status = observed?.Value is null ? "MISSING" : normalized is null ? "INVALID_UNIT_OR_PRECISION" :
                normalized < 0 ? "NEGATIVE" : "VALID";
            results.Add(new(rule.Code, normalized, rule.Unit, rule.Minimum, rule.Maximum, status));
            if (status != "VALID") reasons.Add("MEASUREMENT_" + status);
        }
        if (reasons.Count != 0) return Result("NEEDS_SUPPLEMENT", "BLOCKED", results, reasons);
        if (policyRules is null) return Result("READY", "NORMAL_CANDIDATE", results, ["NO_APPLICABLE_POLICY"]);
        foreach (var stop in requiredStops)
        {
            if (!stops.TryGetValue(stop, out var value) || value is null)
                reasons.Add("STOP_OBSERVATION_REQUIRED");
            else if (value.Value) reasons.Add("STOP_WORK_REQUIRED");
        }
        if (reasons.Count != 0) return Result(reasons.Contains("STOP_OBSERVATION_REQUIRED", StringComparer.Ordinal)
            ? "NEEDS_SUPPLEMENT" : "READY", "BLOCKED", results, reasons);
        results.Clear();
        foreach (var rule in policyRules)
        {
            var fact = measurements.SingleOrDefault(x => x.Code == rule.Code);
            var value = Normalize(fact, rule.Unit);
            var state = value is null ? "MISSING_OR_INVALID" :
                value < rule.Minimum || value > rule.Maximum ? "OUTSIDE_THRESHOLD" : "PASS";
            results.Add(new(rule.Code, value, rule.Unit, rule.Minimum, rule.Maximum, state));
            if (state == "MISSING_OR_INVALID") reasons.Add("POLICY_MEASUREMENT_REQUIRED");
            else if (state == "OUTSIDE_THRESHOLD") reasons.Add("POLICY_THRESHOLD_EXCEEDED");
        }
        if (reasons.Contains("POLICY_MEASUREMENT_REQUIRED", StringComparer.Ordinal))
            return Result("NEEDS_SUPPLEMENT", "BLOCKED", results, reasons);
        return Result("READY", reasons.Count == 0 ? "ELIGIBLE" : "NORMAL_CANDIDATE", results, reasons);
    }

    public static decimal? Normalize(PolicyPointMeasurement? input, string targetUnit)
    {
        if (input?.Value is not decimal value || !TryUnit(input.Unit, out var from, out var fromScale) ||
            !TryUnit(targetUnit, out var to, out var toScale) || from != to) return null;
        try
        {
            var normalized = checked(value * fromScale / toScale);
            if (normalized > 99999999999999.999999m || normalized < -99999999999999.999999m ||
                decimal.Round(normalized, 6) != normalized ||
                checked(normalized * toScale / fromScale) != value) return null;
            return normalized;
        }
        catch (OverflowException) { return null; }
    }

    private static bool ValidRules(IReadOnlyList<RepairMeasurementRule> rules)
        => rules.All(x => x is not null && !string.IsNullOrWhiteSpace(x.Code) &&
            TryUnit(x.Unit, out _, out _) && x.Minimum >= 0 && x.Maximum >= x.Minimum &&
            x.Maximum <= 99999999999999.999999m && decimal.Round(x.Minimum, 6) == x.Minimum &&
            decimal.Round(x.Maximum, 6) == x.Maximum) &&
            rules.Select(x => x.Code).Distinct(StringComparer.Ordinal).Count() == rules.Count;

    private static PolicyPointEvaluation Result(string readiness, string disposition,
        IReadOnlyList<PolicyPointRuleResult> rules, IEnumerable<string> reasons)
        => new(readiness, disposition, rules, reasons.Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal).ToArray());

    private static bool TryUnit(string unit, out int dimension, out decimal scale)
    {
        (dimension, scale) = unit switch
        {
            "mm" => (1, 0.001m),
            "cm" => (1, 0.01m),
            "m" => (1, 1m),
            "mm2" or "mm²" => (2, 0.000001m),
            "cm2" or "cm²" => (2, 0.0001m),
            "m2" or "m²" => (2, 1m),
            "mm3" or "mm³" => (3, 0.000000001m),
            "cm3" or "cm³" => (3, 0.000001m),
            "m3" or "m³" => (3, 1m),
            _ => (0, 0m)
        };
        return dimension != 0;
    }
}
