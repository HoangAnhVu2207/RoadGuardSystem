using RoadGuardSystem.BusinessObjects.PersistenceFacts.Inspections;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using Xunit;

namespace RoadGuardSystem.UnitTests.Inspections;

public sealed class FieldLocationComparisonTests
{
    [Theory]
    [InlineData(99.9, "WITHIN_THRESHOLD")]
    [InlineData(100, "OUTSIDE_THRESHOLD")]
    [InlineData(100.1, "OUTSIDE_THRESHOLD")]
    public void Applies_the_threshold_without_rounding(double meters, string status)
    {
        Assert.Equal(status, FieldLocationComparison.Classify(meters));
    }

    [Theory]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", true, 5, 5, true)]
    [InlineData("BEFORE", "POST_REPAIR_CAPTURE", true, 5, 5, false)]
    [InlineData("AFTER", "PRE_EXECUTION", true, 5, 5, false)]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", false, 5, 5, false)]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", true, -1, 5, false)]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", true, 5, 8, false)]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", true, 5, 11, false)]
    [InlineData("AFTER", "POST_REPAIR_CAPTURE", true, 5, null, false)]
    public void After_gps_requires_verified_capture_and_gps_recorded_between_finish_and_capture(string purpose,
        string checklist, bool verified, int captureSeconds, int? gpsSeconds, bool expected)
    {
        var finish = DateTimeOffset.UnixEpoch.AddDays(1);
        var capture = new FieldEvidenceDeclarationFact(Guid.NewGuid(), Guid.NewGuid(), purpose,
            new string('a', 64), "image/jpeg", finish.AddSeconds(captureSeconds), checklist,
            Coordinates: new(106, 10, 3, "GPS", gpsSeconds is int seconds ? finish.AddSeconds(seconds) : null));

        Assert.Equal(expected, FieldLocationComparison.RepairCapture(capture, verified, finish, finish.AddSeconds(10)) is not null);
    }
}
