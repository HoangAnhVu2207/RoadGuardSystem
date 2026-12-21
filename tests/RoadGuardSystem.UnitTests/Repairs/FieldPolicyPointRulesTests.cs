using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FieldPolicyPointRulesTests
{
    private static readonly RepairMeasurementRule[] Schema = [new("depth", "mm", 0, 1000000)];
    private static readonly RepairMeasurementRule[] Policy = [new("depth", "mm", 1, 10)];
    [Theory]
    [InlineData(1, "ELIGIBLE")]
    [InlineData(10, "ELIGIBLE")]
    [InlineData(0, "NORMAL_CANDIDATE")]
    [InlineData(11, "NORMAL_CANDIDATE")]
    public void BoundariesAreInclusiveAndOutsideIsMeasuredNormal(decimal value, string disposition)
    {
        var result = FieldPolicyPointRules.Evaluate(Schema, [new("depth", value, "mm")], Policy, [], new Dictionary<string, bool?>());
        Assert.Equal("READY", result.MeasurementReadiness);
        Assert.Equal(disposition, result.FastTrackDisposition);
    }
    [Fact]
    public void NoPolicyCanReferOnlyWhenIndependentMeasurementSchemaIsComplete()
    {
        var result = FieldPolicyPointRules.Evaluate(Schema, [new("depth", 2, "mm")], null, [], new Dictionary<string, bool?>());
        Assert.Equal("NORMAL_CANDIDATE", result.FastTrackDisposition);
        Assert.Contains("NO_APPLICABLE_POLICY", result.ReasonCodes);
        Assert.Equal("CONFIGURATION_BLOCKED", FieldPolicyPointRules.Evaluate([], [], null, [], new Dictionary<string, bool?>()).MeasurementReadiness);
        Assert.Equal("NEEDS_SUPPLEMENT", FieldPolicyPointRules.Evaluate(Schema, [], null, [], new Dictionary<string, bool?>()).MeasurementReadiness);
    }
    [Theory]
    [InlineData("cm", 1, true)]
    [InlineData("m", 0.01, true)]
    [InlineData("m2", 1, false)]
    [InlineData("unknown", 1, false)]
    [InlineData("m", 0.0100000001, false)]
    public void ConversionCannotRoundOutsideMeasurementsOrChangeDimensions(string unit, decimal value, bool eligible)
    {
        var result = FieldPolicyPointRules.Evaluate(Schema, [new("depth", value, unit)], Policy, [], new Dictionary<string, bool?>());
        Assert.Equal(eligible, result.Eligible);
        if (!eligible) Assert.Equal("NEEDS_SUPPLEMENT", result.MeasurementReadiness);
    }
    [Fact]
    public void UnknownOrActiveSafetyConditionNeverGrantsExecution()
    {
        var facts = new PolicyPointMeasurement[] { new("depth", 2, "mm") };
        Assert.Equal("NEEDS_SUPPLEMENT", FieldPolicyPointRules.Evaluate(Schema, facts, Policy, ["traffic"], new Dictionary<string, bool?>()).MeasurementReadiness);
        var stopped = FieldPolicyPointRules.Evaluate(Schema, facts, Policy, ["traffic"], new Dictionary<string, bool?> { ["traffic"] = true });
        Assert.Equal("BLOCKED", stopped.FastTrackDisposition);
        Assert.Contains("STOP_WORK_REQUIRED", stopped.ReasonCodes);
    }
    [Fact]
    public void DuplicateSamplesAndUnknownRequiredValuesAreNotNormalReady()
    {
        Assert.Equal("NEEDS_SUPPLEMENT", FieldPolicyPointRules.Evaluate(Schema, [new("depth", 2, "mm"), new("depth", 2, "mm")],
            Policy, [], new Dictionary<string, bool?>()).MeasurementReadiness);
        Assert.Equal("NEEDS_SUPPLEMENT", FieldPolicyPointRules.Evaluate(Schema,
            [new("depth", 2, "mm"), new("unconfigured", 2, "mm")], Policy, [], new Dictionary<string, bool?>()).MeasurementReadiness);
        Assert.Equal("NEEDS_SUPPLEMENT", FieldPolicyPointRules.Evaluate(Schema, [new("depth", null, "mm")],
            Policy, [], new Dictionary<string, bool?>()).MeasurementReadiness);
    }
}
