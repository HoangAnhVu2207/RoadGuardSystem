using Xunit;
using RoadGuardSystem.BusinessObjects.Offline;

namespace RoadGuardSystem.UnitTests.Offline;

public sealed class FastTrackOfflineWindowTests
{
    private static readonly DateTimeOffset Issued = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
    private static readonly DateTimeOffset Expiry = Issued.AddHours(9);
    private static readonly DateTimeOffset Received = Expiry.AddHours(40);

    [Fact]
    public void TimingUsesBothSignedDeclarationAndEstimatedWindow()
    {
        Assert.Null(FastTrackOfflineWindow.Evaluate(Issued, Expiry, Expiry.AddHours(72), Received,
            Issued, Expiry.AddTicks(-1), Estimate(Issued), Estimate(Expiry.AddTicks(-1))));
        Assert.Equal("fast_track_offline_execution_expired",
            FastTrackOfflineWindow.Evaluate(Issued, Expiry, Expiry.AddHours(72), Received,
                Issued, Expiry, Estimate(Issued), Estimate(Expiry.AddTicks(-1))));
        Assert.Equal("fast_track_offline_execution_expired",
            FastTrackOfflineWindow.Evaluate(Issued, Expiry, Expiry.AddHours(72), Received,
                Issued, Expiry.AddTicks(-1), Estimate(Issued), Estimate(Expiry)));
    }

    [Fact]
    public void AdmissionDeadlineAndUnprovenTimesAreDistinguished()
    {
        Assert.Equal("fast_track_offline_sync_deadline_exceeded",
            FastTrackOfflineWindow.Evaluate(Issued, Expiry, Expiry.AddHours(72), Expiry.AddHours(72),
                Issued, Issued.AddMinutes(30), Estimate(Issued), Estimate(Issued.AddMinutes(30))));
        Assert.Equal("fast_track_offline_time_unproven",
            FastTrackOfflineWindow.Evaluate(Issued, Expiry, Expiry.AddHours(72), Received,
                Issued, Issued.AddMinutes(30), Estimate(Issued), null));
    }

    [Fact]
    public void NewAuthorityAcceptsLateReceiptAndFinishAfterTheStartDeadline()
    {
        var received = Expiry.AddHours(80);
        var start = Expiry.AddTicks(-1);
        var finish = Expiry.AddMinutes(10);

        Assert.Null(FastTrackOfflineWindow.Evaluate(Issued, Expiry, null, received,
            start, finish, Estimate(start), Estimate(finish)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void NewAuthorityStillDeniesWhenClaimedOrEstimatedStartReachesDeadline(bool claimedStartIsLate)
    {
        var validStart = Expiry.AddTicks(-1);
        var claimed = claimedStartIsLate ? Expiry : validStart;
        var estimated = claimedStartIsLate ? validStart : Expiry;
        var finish = Expiry.AddMinutes(10);

        Assert.Equal("fast_track_offline_execution_expired",
            FastTrackOfflineWindow.Evaluate(Issued, Expiry, null, Received,
                claimed, finish, Estimate(estimated), Estimate(finish)));
    }

    private static OfflineTimeAssessment Estimate(DateTimeOffset value) =>
        new("OFFLINE_MONOTONIC_ESTIMATE_V1", 1, "CONSISTENT_UNDER_ASSUMPTIONS",
            [], Guid.Empty, null, null, Received, value);
}
