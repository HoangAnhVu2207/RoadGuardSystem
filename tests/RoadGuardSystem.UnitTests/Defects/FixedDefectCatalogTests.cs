using RoadGuardSystem.BusinessObjects.Catalogs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Defects;

public sealed class FixedDefectCatalogTests
{
    [Theory]
    [InlineData("POTHOLE", true)]
    [InlineData("pothole", false)]
    [InlineData("POTHOLE ", false)]
    [InlineData("CRACK", false)]
    public void RecognizesExactCodes(string code, bool expected)
        => Assert.Equal(expected, FixedDefectCatalog.Contains(code));

    [Fact]
    public void CompletenessRequiresSixDistinctCanonicalCodes()
    {
        string[] fiveCodes = ["ALLIGATOR_CRACK", "LONGITUDINAL_CRACK", "OBLIQUE_CRACK", "POTHOLE", "REPAIR_PATCH"];
        Assert.False(FixedDefectCatalog.IsComplete([.. fiveCodes, "POTHOLE", "transverse_crack", "CRACK"]));
        Assert.True(FixedDefectCatalog.IsComplete([.. fiveCodes, "TRANSVERSE_CRACK", "CRACK"]));
    }
}
