using System.Security.Cryptography;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class RepairGroupingTests
{
    private static readonly Guid Project = Guid.NewGuid(), Road = Guid.NewGuid(), Route = Guid.NewGuid();
    private static RepairGroupingCandidate Candidate(decimal? chainage) => new(Guid.NewGuid(), Project, Road,
        Route, "MAIN", "PATCH", chainage, Convert.ToBase64String(RandomNumberGenerator.GetBytes(8)), true, false, false, "actual-frame-v1");

    [Fact]
    public void SuggestionsBoundEntireSpanAndDoNotJoinAnEightyMeterChain()
    {
        var rows = new[] { Candidate(100), Candidate(130), Candidate(180), Candidate(260) };
        var result = RepairGrouping.Suggest(rows.Reverse());
        var group = Assert.Single(result.Suggestions);
        Assert.Equal(new[] { rows[0].DefectId, rows[1].DefectId, rows[2].DefectId }, group.Members.Select(row => row.DefectId));
        Assert.Equal(80, group.ToMeters - group.FromMeters);
        Assert.Equal(new RepairGroupingExclusion(rows[3].DefectId, "SINGLE_ELIGIBLE_POINT"), Assert.Single(result.Exclusions));
    }

    [Fact]
    public void GroupsExactlyOneHundredMetersButSeparatesDifferentProjectRoadRoutePartAndMethod()
    {
        var left = Candidate(0); var right = Candidate(100);
        var excluded = new[]
        {
            Candidate(20) with { ProjectId = Guid.NewGuid() },
            Candidate(20) with { PhysicalRoadId = Guid.NewGuid() },
            Candidate(20) with { RouteVersionId = Guid.NewGuid() },
            Candidate(20) with { RoadPart = "OTHER_SIDE" },
            Candidate(20) with { MethodCode = "OTHER_METHOD" },
            Candidate(20) with { LocationVersion = "different-explicit-frame" }
        };
        var result = RepairGrouping.Suggest(excluded.Prepend(left).Append(right));
        Assert.Equal(2, Assert.Single(result.Suggestions).Members.Count);
        Assert.Equal(6, result.Exclusions.Count);
        Assert.All(result.Exclusions, row => Assert.Equal("SINGLE_ELIGIBLE_POINT", row.Reason));
    }

    [Fact]
    public void UnknownLocationMethodOrRoadPartAndUrgentOrReservedWorkCannotEnterSuggestions()
    {
        var rows = new[]
        {
            Candidate(null), Candidate(10) with { RoadPart = null }, Candidate(10) with { MethodCode = " " },
            Candidate(10) with { IsConfirmed = false }, Candidate(10) with { HasConflictingWork = true },
            Candidate(10) with { IsUrgent = true }, Candidate(-1), Candidate(0.0001m),
            Candidate(10) with { Version = "" }, Candidate(10) with { RouteVersionId = Guid.Empty },
            Candidate(10) with { LocationVersion = null }
        };
        var result = RepairGrouping.Suggest(rows);
        Assert.Empty(result.Suggestions);
        Assert.Equal(rows.Length, result.Exclusions.Count);
        var reasons = result.Exclusions.ToDictionary(row => row.DefectId, row => row.Reason);
        Assert.Equal("CHAINAGE_UNAVAILABLE", reasons[rows[0].DefectId]);
        Assert.Equal("ROAD_PART_MISSING", reasons[rows[1].DefectId]);
        Assert.Equal("REPAIR_METHOD_MISSING", reasons[rows[2].DefectId]);
        Assert.Equal("SOURCE_NOT_CONFIRMED", reasons[rows[3].DefectId]);
        Assert.Equal("REPAIR_SCOPE_ALREADY_RESERVED", reasons[rows[4].DefectId]);
        Assert.Equal("URGENT_SEPARATE_COORDINATION", reasons[rows[5].DefectId]);
        Assert.Equal("CHAINAGE_UNAVAILABLE", reasons[rows[6].DefectId]);
        Assert.Equal("CHAINAGE_UNAVAILABLE", reasons[rows[7].DefectId]);
        Assert.Equal("SOURCE_VERSION_MISSING", reasons[rows[8].DefectId]);
        Assert.Equal("ROUTE_CONTEXT_MISSING", reasons[rows[9].DefectId]);
        Assert.Equal("SOURCE_FRAME_MISSING", reasons[rows[10].DefectId]);
    }

    [Fact]
    public void OrderingIsDeterministicAndKeepsVersionsWithoutMutatingInput()
    {
        var rows = new[] { Candidate(15), Candidate(15), Candidate(0), Candidate(100), Candidate(201), Candidate(202) };
        var expected = RepairGrouping.Suggest(rows);
        var actual = RepairGrouping.Suggest(rows.Reverse());
        Assert.Equal(expected.Suggestions.SelectMany(group => group.Members).Select(row => (row.DefectId, row.Version)),
            actual.Suggestions.SelectMany(group => group.Members).Select(row => (row.DefectId, row.Version)));
        Assert.Equal(15, rows[0].ChainageMeters);
        Assert.Equal(2, actual.Suggestions.Count);
        Assert.All(actual.Suggestions, group => Assert.InRange(group.ToMeters - group.FromMeters, 0, 100));
    }

    [Fact]
    public void InvalidClosureDoesNotPartiallyMutateGroupAndHistoricalClosureCannotBeRewritten()
    {
        var at = DateTimeOffset.UtcNow;
        var group = NormalDispatchGroup.Create(Guid.NewGuid(), Project, "Retained coordination", Guid.NewGuid(), at);
        Assert.Throws<InvalidOperationException>(() => group.Close(false, "Valid reason", at.AddSeconds(-1)));
        Assert.Throws<ArgumentException>(() => group.Close(true, " ", at));
        Assert.Equal("PLANNED", group.State); Assert.Null(group.ClosedAt); Assert.Null(group.ClosureReason);
        group.Close(false, "Cancelled coordination; native assignments remain", at);
        Assert.Equal("CANCELLED", group.State);
        Assert.Throws<InvalidOperationException>(() => group.Close(true, "Cannot rewrite cancellation", at.AddSeconds(1)));
        Assert.Equal("CANCELLED", group.State); Assert.Equal(at, group.ClosedAt);
    }

    [Fact]
    public void DuplicateDefectIdentityIsAnInvalidInputRatherThanTwoDispatchPoints()
    {
        var row = Candidate(0);
        Assert.Throws<ArgumentException>(() => RepairGrouping.Suggest([row, row with { ChainageMeters = 10 }]));
    }
}
