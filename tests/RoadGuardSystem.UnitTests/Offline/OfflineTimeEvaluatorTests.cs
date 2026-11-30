using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using Xunit;

namespace RoadGuardSystem.UnitTests.Offline;

public sealed class OfflineTimeEvaluatorTests
{
    private static readonly DateTimeOffset Issued = DateTimeOffset.Parse("2026-11-30T00:00:00Z");
    private static readonly Guid AnchorId = Guid.NewGuid();
    private static readonly string Version = new('a', 64);
    private static OfflineTimeAnchor Anchor() => new(AnchorId, 1, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), 1, new string('b', 64), Issued.AddMilliseconds(-20), Issued, 10000,
        "MILLISECONDS", "ANDROID_BOOT_COUNT", "42", Version);
    private static OfflineTimeObservation Observation() => new(AnchorId, Version, "MILLISECONDS", 10100, 11100, "ANDROID_BOOT_COUNT", "42", true);
    private sealed class Clock : TimeProvider { public override DateTimeOffset GetUtcNow() => Issued.AddHours(1); }

    [Theory]
    [InlineData(-1, 10100, 11100, "MONOTONIC_ORDER_INVALID")]
    [InlineData(10000, -1, 11100, "MONOTONIC_ORDER_INVALID")]
    [InlineData(10000, 9999, 11100, "MONOTONIC_ORDER_INVALID")]
    [InlineData(10000, 10100, 10099, "MONOTONIC_ORDER_INVALID")]
    [InlineData(0, 100, long.MaxValue, "MONOTONIC_ARITHMETIC_OVERFLOW")]
    [InlineData(0, long.MaxValue, long.MaxValue, "MONOTONIC_ARITHMETIC_OVERFLOW")]
    public void InvalidMonotonicNeverGetsEstimate(long sent, long received, long at, string reason)
    {
        var result = new OfflineTimeEvaluator(new Clock()).Evaluate(Anchor() with { RequestSentMonotonicMilliseconds = sent },
            Observation() with { AnchorReceivedMonotonicMilliseconds = received, EventMonotonicMilliseconds = at }, true, Issued);
        Assert.Equal("CONTRADICTORY", result.Status); Assert.Contains(reason, result.Reasons);
        Assert.Null(result.EstimatedAt); Assert.False(result.OriginalTimeVerified);
    }

    [Theory]
    [InlineData("NO_METADATA", "METADATA_MISSING")]
    [InlineData("NO_ANCHOR", "SOURCE_INVALID")]
    [InlineData("REVOKED", "SOURCE_INVALID")]
    [InlineData("WRONG_ID", "SOURCE_INVALID")]
    [InlineData("WRONG_VERSION", "SOURCE_INVALID")]
    [InlineData("UNITS", "SOURCE_INVALID")]
    [InlineData("NO_CONTINUITY", "INSUFFICIENT")]
    [InlineData("REPLAYED_EXCHANGE", "INSUFFICIENT")]
    [InlineData("REBOOT", "INSUFFICIENT")]
    [InlineData("NO_SEND", "INSUFFICIENT")]
    [InlineData("NO_RECEIVE", "INSUFFICIENT")]
    [InlineData("NO_EVENT", "INSUFFICIENT")]
    [InlineData("SERVER_FUTURE", "CONTRADICTORY")]
    [InlineData("SERVER_REVERSED", "CONTRADICTORY")]
    [InlineData("SERVER_PROCESSING", "CONTRADICTORY")]
    [InlineData("FUTURE_ESTIMATE", "CONTRADICTORY")]
    public void AssessmentKeepsDistinctUnavailableAndContradictoryOutcomes(string scenario, string status)
    {
        var anchor = Anchor(); var observation = Observation();
        if (scenario == "NO_ANCHOR") anchor = null;
        if (scenario == "NO_METADATA") observation = null;
        if (scenario == "WRONG_ID") observation = observation! with { AnchorId = Guid.NewGuid() };
        if (scenario == "WRONG_VERSION") observation = observation! with { AnchorVersion = new string('c', 64) };
        if (scenario == "UNITS") observation = observation! with { Unit = "SECONDS" };
        if (scenario == "NO_CONTINUITY") observation = observation! with { ContinuityKind = "UNAVAILABLE", ContinuityValue = null };
        if (scenario == "REPLAYED_EXCHANGE") observation = observation! with { OriginalExchangeObserved = false };
        if (scenario == "REBOOT") observation = observation! with { ContinuityValue = "43" };
        if (scenario == "NO_SEND") anchor = anchor! with { RequestSentMonotonicMilliseconds = null };
        if (scenario == "NO_RECEIVE") observation = observation! with { AnchorReceivedMonotonicMilliseconds = null };
        if (scenario == "NO_EVENT") observation = observation! with { EventMonotonicMilliseconds = null };
        if (scenario == "SERVER_FUTURE") anchor = anchor! with { ServerIssuedAt = Issued.AddHours(2) };
        if (scenario == "SERVER_REVERSED") anchor = anchor! with { ServerObservedAt = Issued.AddMilliseconds(1) };
        if (scenario == "SERVER_PROCESSING") anchor = anchor! with { ServerObservedAt = Issued.AddSeconds(-1) };
        if (scenario == "FUTURE_ESTIMATE") observation = observation! with { EventMonotonicMilliseconds = 10000000 };
        var result = new OfflineTimeEvaluator(new Clock()).Evaluate(anchor, observation, scenario != "REVOKED", Issued);
        Assert.Equal(status, result.Status); Assert.Null(result.EstimatedAt); Assert.Null(result.UncertaintyMilliseconds);
    }

    [Theory]
    [InlineData(-20)]
    [InlineData(0)]
    [InlineData(30)]
    public void WallClockChangesNeverTurnConditionalEstimateIntoVerifiedTime(int claimDays)
    {
        var result = new OfflineTimeEvaluator(new Clock()).Evaluate(Anchor(), Observation(), true, Issued.AddDays(claimDays));
        Assert.Equal("CONSISTENT_UNDER_ASSUMPTIONS", result.Status);
        Assert.Equal(Issued.AddMilliseconds(1040), result.EstimatedAt); // 100ms RTT minus20ms server processing, divided by2.
        Assert.Equal(100, result.RoundTripMilliseconds); Assert.Equal(20, result.ServerProcessingMilliseconds);
        Assert.Null(result.UncertaintyMilliseconds); Assert.Equal("UNKNOWN", result.UncertaintyStatus);
        Assert.Contains("CLOCK_DRIFT_UNKNOWN", result.Reasons); Assert.False(result.OriginalTimeVerified);
    }

    [Theory]
    [InlineData("MISSING", "INSUFFICIENT")]
    [InlineData("REBOOT", "INSUFFICIENT")]
    [InlineData("REVERSED", "CONTRADICTORY")]
    [InlineData("OK", "CONSISTENT_UNDER_ASSUMPTIONS")]
    public void FinishRequiresSameClaimedContinuityAndMonotonicOrder(string scenario, string status)
    {
        var previous = scenario == "MISSING" ? null : Observation() with
        {
            EventMonotonicMilliseconds = scenario == "REVERSED" ? 12000 : 10500,
            ContinuityValue = scenario == "REBOOT" ? "41" : "42"
        };
        var result = new OfflineTimeEvaluator(new Clock()).Evaluate(Anchor(), Observation(), true, Issued, previous, true);
        Assert.Equal(status, result.Status);
    }

    [Theory]
    [InlineData("ANDROID_BOOT_COUNT", "42", true)]
    [InlineData("ANDROID_BOOT_COUNT", "random-app-id", false)]
    [InlineData("ANDROID_BOOT_COUNT", "-1", false)]
    [InlineData("UNAVAILABLE", null, true)]
    [InlineData("UNAVAILABLE", "fake-boot", false)]
    [InlineData("APP_RANDOM_UUID", "42", false)]
    public void ContinuityDoesNotAdvertiseAppRandomIdentifiersAsPlatformEvidence(string kind, string? value, bool valid)
        => Assert.Equal(valid, OfflineTimeEvaluator.ContinuityShape(kind, value));
}
