using RoadGuardSystem.BusinessObjects.Inspections;
using Xunit;

namespace RoadGuardSystem.UnitTests.Inspections;

public sealed class NormalRepairReviewRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(9, null, null, true, 9, null)]
    [InlineData(7, null, null, true, null, "round_deadline_required")]
    [InlineData(7, 8, null, true, null, "round_deadline_required")]
    [InlineData(7, 8, 10, true, 10, null)]
    [InlineData(7, 10, 11, true, null, "round_deadline_conflict")]
    [InlineData(7, 10, 10, true, 10, null)]
    [InlineData(7, 10, null, true, 10, null)]
    [InlineData(9, null, 8, true, null, "round_deadline_required")]
    [InlineData(7, null, null, false, null, null)]
    [InlineData(9, null, 10, false, 10, null)]
    public void UsesOneRoundDeadlineAndValidatesAtTheLastReview(
        int due, int? reserved, int? requested, bool opensRound, int? expected, string? error)
    {
        var result = NormalRepairReviewRules.ResolveDeadline(At(due)!.Value, At(reserved), At(requested), Now, opensRound);

        Assert.Equal(error, result.ErrorCode);
        Assert.Equal(At(expected), result.DueAt);
    }

    private static DateTimeOffset? At(int? hour) => hour is int value ? Now.AddHours(value - Now.Hour) : null;
}
