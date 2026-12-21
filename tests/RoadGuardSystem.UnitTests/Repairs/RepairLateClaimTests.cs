using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class RepairLateClaimTests
{
    [Theory]
    [InlineData("ACCEPT_RESULT", "ACCEPTED_RESULT_ONLY")]
    [InlineData("REJECT", "REJECTED")]
    public void SeparateClaimLifecycleRetainsSubmissionAndTerminalHistory(string decision, string terminal)
    {
        var row = NewClaim(); var root = Guid.NewGuid();
        row.Append(root, "CREATED");
        Assert.Equal("DRAFT", row.State); Assert.Equal(1, row.Revision); Assert.Null(row.LatestSubmissionId);
        var first = Guid.NewGuid(); row.Append(first, "SUBMITTED");
        Assert.Equal("PENDING_PM", row.State); Assert.Equal(first, row.LatestSubmissionId);
        row.Append(Guid.NewGuid(), "REQUEST_SUPPLEMENT");
        Assert.Equal("SUPPLEMENT_REQUIRED", row.State); Assert.Equal(first, row.LatestSubmissionId);
        var second = Guid.NewGuid(); row.Append(second, "SUBMITTED");
        var final = Guid.NewGuid(); row.Append(final, decision);
        Assert.Equal(terminal, row.State); Assert.Equal(second, row.LatestSubmissionId);
        Assert.Equal(final, row.LatestEntryId); Assert.Equal(5, row.Revision);
        foreach (var kind in new[] { "CREATED", "SUBMITTED", "REQUEST_SUPPLEMENT", "REJECT", "ACCEPT_RESULT" })
            Assert.Throws<InvalidOperationException>(() => row.Append(Guid.NewGuid(), kind));
        Assert.Equal(5, row.Revision); Assert.Equal(final, row.LatestEntryId);
    }

    [Theory]
    [InlineData("ACCEPT_RESULT")]
    [InlineData("REJECT")]
    [InlineData("REQUEST_SUPPLEMENT")]
    [InlineData("EXECUTE_START")]
    public void DraftCannotBeReviewedOrExecuteACommand(string kind)
    {
        var row = NewClaim(); row.Append(Guid.NewGuid(), "CREATED");
        Assert.Throws<InvalidOperationException>(() => row.Append(Guid.NewGuid(), kind));
        Assert.Equal("DRAFT", row.State); Assert.Equal(1, row.Revision);
    }

    [Fact]
    public void EmptyEntryCannotAdvanceHead()
    {
        var row = NewClaim();
        Assert.Throws<ArgumentException>(() => row.Append(Guid.Empty, "CREATED"));
        Assert.Throws<InvalidOperationException>(() => row.Append(Guid.NewGuid(), "SUBMITTED"));
        Assert.Equal(0, row.Revision); Assert.Null(row.LatestEntryId);
    }

    private static RepairLateClaim NewClaim() => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), DateTimeOffset.UtcNow);
}
