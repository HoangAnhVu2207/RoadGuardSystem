using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FastTrackOfflinePolicyTests
{
    [Theory]
    [InlineData(48, 40, null, 40)]
    [InlineData(31, 40, null, 31)]
    [InlineData(48, 18, null, 18)]
    [InlineData(48, 40, 27, 27)]
    [InlineData(48, 40, 49, 40)]
    public void NewlyIssuedAuthorityUsesEarliestExpiryWithoutTwentyFourHourCap(
        int taskHours, int warrantyHours, int? policyHours, int expectedHours)
    {
        var issuedAt = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        var policyValidUntil = policyHours is int hours ? issuedAt.AddHours(hours) : (DateTimeOffset?)null;
        Assert.Equal(issuedAt.AddHours(expectedHours),
            FastTrackPolicyTime.ExecutionDeadline(issuedAt.AddHours(taskHours), issuedAt.AddHours(warrantyHours), policyValidUntil));
    }

    [Theory]
    [InlineData(0, 0, 0, 0, true)]
    [InlineData(10, 59, 1, 50, true)]
    [InlineData(-1, 10, 0, 1, false)]
    [InlineData(10, 60, 1, 50, false)]
    [InlineData(60, 61, 1, 50, false)]
    [InlineData(10, 9, 1, 2, false)]
    [InlineData(10, 20, -1, 2, false)]
    [InlineData(10, 20, 11, 15, false)]
    [InlineData(10, 20, 1, 21, false)]
    [InlineData(10, 20, 5, 4, false)]
    public void AdmissionUsesHalfOpenOriginalWindowAndNeverBackdatesOrUsesClaimInsteadOfServerReceipt(
        int start, int finish, int claimStart, int claimFinish, bool allowed)
    {
        var from = new DateTimeOffset(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
        Assert.Equal(allowed, FastTrackOfflineAdmissionWindow.Contains(from, from.AddMinutes(60),
            from.AddMinutes(start), from.AddMinutes(finish), from.AddMinutes(claimStart), from.AddMinutes(claimFinish)));
        Assert.False(FastTrackOfflineAdmissionWindow.Contains(from, from, from, from, from, from));
    }

    [Fact]
    public void ResultPolicyRequiresFourExplicitAcknowledgmentsAndCannotBeNormalOrSupplement()
    {
        var source = new FastTrackOfflineAcceptance(FastTrackOfflineAcceptance.Policy, true, true, true, true);
        Assert.True(source.IsValid("ACCEPT", "Reviewed exact retained evidence"));
        Assert.False(source.IsValid("SUPPLEMENT", "Reviewed exact retained evidence"));
        foreach (var invalid in new[] { source with { EvidenceReviewed = false }, source with { OriginalTimeUnverifiedAcknowledged = false },
            source with { AfterEvidenceConfirmed = false }, source with { AuthorizationWindowReviewed = false }, source with { Basis = NormalOfflineAcceptance.Policy } })
            Assert.False(invalid.IsValid("ACCEPT", "Reviewed exact retained evidence"));
    }
}
