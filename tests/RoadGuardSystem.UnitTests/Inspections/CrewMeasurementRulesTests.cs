using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Inspections;

public sealed class CrewMeasurementRulesTests
{
    private static readonly JsonSerializerOptions WebJsonOptions = new(JsonSerializerDefaults.Web);
    [Fact]
    public void AlligatorRuleUsesActualAffectedArea()
    {
        var rule = Assert.Single(CrewMeasurementRules.VersionOne(), item => item.Code == "ALLIGATOR_CRACK");
        Assert.Equal("areaM2", Assert.Single(rule.RequiredFields));
        Assert.Equal("m2", rule.Units["areaM2"]);

        var missing = CrewMeasurementRules.Validate(rule, new(LengthMm: 1250, WidthMm: 1700));
        Assert.Equal(new CrewResultIssue("measurements", "areaM2", "required"), Assert.Single(missing.Issues));

        var supplied = JsonSerializer.Deserialize<ProjectFastTrackMeasurements>("""{"areaM2":"2.125"}""",
            WebJsonOptions);
        Assert.Empty(CrewMeasurementRules.Validate(rule, supplied).Issues);
    }
}
