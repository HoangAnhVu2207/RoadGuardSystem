using RoadGuardSystem.BusinessObjects.Cases;
using Xunit;

namespace RoadGuardSystem.UnitTests.Cases;

public sealed class CaseVerificationTests
{
    private static readonly Guid Case = Guid.NewGuid(), Project = Guid.NewGuid(), Route = Guid.NewGuid();
    private static readonly Guid R17 = Guid.NewGuid(), R18 = Guid.NewGuid();
    private static readonly Guid P1 = Guid.NewGuid(), P2 = Guid.NewGuid(), P3 = Guid.NewGuid();
    private static readonly Guid D1 = Guid.NewGuid(), D2 = Guid.NewGuid();

    private static CaseVerificationSource Positive(Guid? defect) =>
        new(Guid.NewGuid(), CaseVerificationMethod.Field, Guid.NewGuid(), Guid.NewGuid(), "CONFIRMED",
            null, defect, [new(Guid.NewGuid(), Guid.NewGuid())], "review-1");

    private static CaseVerification Resolve(params CaseVerificationPoint[] points) =>
        CaseVerification.Resolve(Case, Project, Route, "case-1", [R17], points);

    [Fact]
    public void K17CountsEachPointOnceWhenReportsShareADefect()
    {
        var first = Positive(D1);
        var second = Positive(D1);
        var third = Positive(D1);
        var result = CaseVerification.Resolve(Case, Project, Route, "case-1", [R17, R18],
            [new(R17, P1, 1, [first, second]), new(R17, P2, 1, []), new(R18, P3, 1, [third])]);

        Assert.Equal(2, result.Reports.Count);
        Assert.False(result.Reports.Single(r => r.ReportId == R17).Ready);
        Assert.True(result.Reports.Single(r => r.ReportId == R18).Ready);
        Assert.Equal(3, result.TotalPoints);
        Assert.Equal(2, result.ReadyPoints);
        Assert.False(result.Ready);
        Assert.Equal(CaseConclusionOutcome.NeedsEvidence, result.SuggestedOutcome);
        Assert.Equal(D1, Assert.Single(result.DefectIds));
        Assert.Equal(3, result.EvidenceIds.Count);
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], result.EvidenceIds));
    }

    private static CaseVerificationSource Negative() =>
        Positive(null) with { Outcome = "NO_DEFECT", Reason = "Surface intact" };

    [Fact]
    public void ReadyK17RequiresTheExactDistinctDefectsAndAllThreeEvidenceIds()
    {
        var a = Positive(D1);
        var b = Positive(D2);
        var c = Positive(D1);
        var result = CaseVerification.Resolve(Case, Project, Route, "case-1", [R17, R18],
            [new(R17, P1, 1, [a]), new(R17, P2, 1, [b]), new(R18, P3, 1, [c])]);
        Guid[] ids = [a.Evidence[0].EvidenceId, b.Evidence[0].EvidenceId, c.Evidence[0].EvidenceId];

        Assert.True(result.Ready);
        Assert.Equal(3, result.ReadyPoints);
        Assert.Equal(CaseConclusionOutcome.Confirmed, result.SuggestedOutcome);
        Assert.True(result.Allows(CaseConclusionOutcome.Confirmed, [D2, D1], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1, D1], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1, Guid.NewGuid()], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1, D2], [ids[0], ids[1], ids[1]]));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1, D2], [ids[0], ids[1], Guid.NewGuid()]));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1, D2], [.. ids, Guid.NewGuid()]));
        Assert.False(result.Allows(CaseConclusionOutcome.NoDefect, [], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.Unknown, [D1, D2], ids));
    }

    [Fact]
    public void MixedConclusionKeepsTheNegativePointEvidenceAndRejectsFileAndResultIds()
    {
        var a = Positive(D1);
        var b = Negative();
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [a]), new(R17, P2, 1, [b]));
        var id = a.Evidence[0].EvidenceId;

        Assert.True(result.Allows(CaseConclusionOutcome.Confirmed, [D1], [id, b.Evidence[0].EvidenceId]));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], [id]));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], [id, b.Evidence[0].FileId]));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], [id, b.ResultId!.Value]));
    }

    [Fact]
    public void AllNegativeIncludingExistingEvidenceAllowsOnlyNoDefectAsFinalOutcome()
    {
        var a = Negative() with { Method = CaseVerificationMethod.ExistingEvidence, TaskId = null, ResultId = null };
        var b = Negative();
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [a]), new(R17, P2, 1, [b]));
        Guid[] ids = [a.Evidence[0].EvidenceId, b.Evidence[0].EvidenceId];

        Assert.Equal(CaseConclusionOutcome.NoDefect, result.SuggestedOutcome);
        Assert.Empty(result.DefectIds);
        Assert.True(result.Allows(CaseConclusionOutcome.NoDefect, [], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.NoDefect, [D1], ids));
        Assert.False(result.Allows(CaseConclusionOutcome.NoDefect, [], []));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], ids));
    }

    [Fact]
    public void NeedsEvidenceRemainsAvailableButCannotReferenceForeignOrBlockedIds()
    {
        var good = Positive(D1);
        var pending = Positive(D2) with { BlockedReason = "wrong_round" };
        var other = Positive(D2);
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [good]), new(R17, P2, 1, [pending]),
            new(R18, P3, 1, [other]));

        Assert.False(result.Ready);
        Assert.Equal(2, result.TotalPoints);
        Assert.True(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], []));
        Assert.True(result.Allows(CaseConclusionOutcome.NeedsEvidence, [D1], [good.Evidence[0].EvidenceId]));
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [D2], []));
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [D1, D1], []));
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], [pending.Evidence[0].EvidenceId]));
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], [other.Evidence[0].EvidenceId]));
    }

    [Theory]
    [InlineData("negative-no-reason", "missing_reason")]
    [InlineData("negative-with-defect", "source_conflict")]
    [InlineData("no-link", "needs_link")]
    [InlineData("no-evidence", "missing_evidence")]
    [InlineData("no-file", "missing_evidence")]
    [InlineData("no-evidence-id", "missing_evidence")]
    [InlineData("no-task", "source_not_ready")]
    [InlineData("no-result", "missing_result")]
    [InlineData("wrong-round", "wrong_round")]
    [InlineData("unknown", "source_not_ready")]
    [InlineData("drone", "source_not_ready")]
    [InlineData("insufficient", "insufficient")]
    [InlineData("no-review", "source_not_ready")]
    [InlineData("empty-source", "source_not_ready")]
    [InlineData("unversioned", "source_not_ready")]
    public void InvalidSourcesCannotCloseTheCase(string scenario, string reason)
    {
        var source = scenario switch
        {
            "negative-no-reason" => Negative() with { Reason = "  " },
            "negative-with-defect" => Negative() with { DefectId = D1 },
            "no-link" => Positive(null),
            "no-evidence" => Negative() with { Evidence = [] },
            "no-file" => Positive(D1) with { Evidence = [new(Guid.NewGuid(), Guid.Empty)] },
            "no-evidence-id" => Positive(D1) with { Evidence = [new(Guid.Empty, Guid.NewGuid())] },
            "no-task" => Positive(D1) with { TaskId = null },
            "no-result" => Positive(D1) with { ResultId = null },
            "wrong-round" => Positive(D1) with { BlockedReason = "wrong_round" },
            "unknown" => Positive(D1) with { Method = CaseVerificationMethod.Unknown },
            "drone" => Negative() with { Method = CaseVerificationMethod.Drone },
            "insufficient" => Positive(null) with { Outcome = "INSUFFICIENT" },
            "no-review" => Positive(D1) with { Outcome = "PENDING_PM" },
            "empty-source" => Positive(D1) with { SourceId = Guid.Empty },
            "unversioned" => Positive(D1) with { Version = "" },
            _ => throw new ArgumentException(scenario)
        };
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [source]));

        Assert.False(result.Ready);
        Assert.Equal(reason, Assert.Single(Assert.Single(result.Reports).Points).MissingReason);
        Assert.Equal(CaseConclusionOutcome.NeedsEvidence, result.SuggestedOutcome);
        Assert.True(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], []));
        Assert.False(result.Allows(CaseConclusionOutcome.NoDefect, [], result.EvidenceIds));
        Assert.False(result.Allows(CaseConclusionOutcome.Confirmed, [D1], result.EvidenceIds));
    }

    [Fact]
    public void UnassignedReportStillBlocksFinalizationEvenWhenOtherReportsAreComplete()
    {
        var result = CaseVerification.Resolve(Case, Project, Route, "case-1", [R17, R18],
            [new(R17, P1, 1, [Negative()])]);

        Assert.False(result.Ready);
        Assert.Empty(result.Reports.Single(r => r.ReportId == R18).Points);
        Assert.False(Resolve().Ready);
        Assert.True(Resolve().Allows(CaseConclusionOutcome.NeedsEvidence, [], []));
    }

    [Fact]
    public void NewUnresolvedReviewSupersedesThePreviousResultForThatReportAndPointOnly()
    {
        var old = Positive(D1);
        var waiting = Positive(null) with { BlockedReason = "pending_pm" };
        var current = new CaseVerificationPoint(R17, P1, 3, [waiting]);
        var previous = new CaseVerificationPoint(R17, P1, 2, [old]);
        var other = new CaseVerificationPoint(R18, P1, 1, [Positive(D2)]);
        var result = CaseVerification.Resolve(Case, Project, Route, "case-1", [R17, R18], [current, other, previous]);

        Assert.Equal(2, result.TotalPoints);
        Assert.Equal(1, result.ReadyPoints);
        Assert.Equal(D2, Assert.Single(result.DefectIds));
        var point = Assert.Single(result.Reports.Single(r => r.ReportId == R17).Points);
        Assert.Equal("pending_pm", point.MissingReason);
        Assert.Equal(waiting.SourceId, Assert.Single(point.Sources).SourceId);
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], [old.Evidence[0].EvidenceId]));
        Assert.Equal(Resolve(current).Version, Resolve(previous, current).Version);
    }

    [Fact]
    public void VersionIsOrderIndependentAndCoversTheCasePointReviewLinkAndEvidence()
    {
        var a = Positive(D1) with { Evidence = [new(Guid.NewGuid(), Guid.NewGuid()), new(Guid.NewGuid(), Guid.NewGuid())] };
        var b = Positive(D1);
        var p = new CaseVerificationPoint(R17, P1, 1, [a, b]);
        var q = new CaseVerificationPoint(R17, P2, 1, [Negative()]);
        var version = Resolve(p, q).Version;
        var reordered = p with { Sources = [b, a with { Evidence = a.Evidence.Reverse().ToArray() }] };

        Assert.Equal(32, Convert.FromBase64String(version).Length);
        Assert.Equal(version, Resolve(q, reordered).Version);
        Assert.NotEqual(version, Resolve(p with { Version = 2 }, q).Version);
        Assert.NotEqual(version, Resolve(p with { Sources = [a with { Version = "review-2" }, b] }, q).Version);
        Assert.NotEqual(version, Resolve(p with { Sources = [a with { DefectId = D2 }, b] }, q).Version);
        Assert.NotEqual(version, Resolve(p with { Sources = [a with { BlockedReason = "wrong_round" }, b] }, q).Version);
        Assert.NotEqual(version, Resolve(p with { Sources = [a with { Evidence = b.Evidence }, b] }, q).Version);
        Assert.NotEqual(version, CaseVerification.Resolve(Case, Project, Route, "case-2", [R17], [p, q]).Version);
        Assert.NotEqual(version, CaseVerification.Resolve(Case, Project, Route, "case-1", [R17, R18], [p, q]).Version);
        Assert.NotEqual(version, CaseVerification.Resolve(Case, Project, Guid.NewGuid(), "case-1", [R17], [p, q]).Version);
    }

    [Fact]
    public void ConflictingCurrentVersionsDoNotLetInputOrderChooseTheOutcome()
    {
        var a = new CaseVerificationPoint(R17, P1, 1, [Positive(D1)]);
        var b = new CaseVerificationPoint(R17, P1, 1, [Negative()]);
        var result = Resolve(a, b);

        Assert.Equal("source_conflict", Assert.Single(Assert.Single(result.Reports).Points).MissingReason);
        Assert.False(result.Ready);
        Assert.Equal(result.Version, Resolve(b, a).Version);
        Assert.Empty(result.EvidenceIds);
    }

    [Fact]
    public void DisagreeingSourcesAtOnePointCannotBecomeAMixedCaseConclusion()
    {
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [Positive(D1), Negative()]));

        Assert.False(result.Ready);
        Assert.Equal("source_conflict", Assert.Single(Assert.Single(result.Reports).Points).MissingReason);
        Assert.Empty(result.DefectIds);
    }

    [Theory]
    [InlineData("source")]
    [InlineData("evidence")]
    [InlineData("result")]
    public void OneSourceResultOrEvidenceCannotSatisfyTwoPoints(string reused)
    {
        var a = Positive(D1);
        var b = reused switch
        {
            "source" => Positive(D1) with { SourceId = a.SourceId },
            "evidence" => Positive(D1) with { Evidence = a.Evidence },
            _ => Positive(D1) with { ResultId = a.ResultId }
        };
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [a]), new(R17, P2, 1, [b]));

        Assert.False(result.Ready);
        Assert.All(Assert.Single(result.Reports).Points, p => Assert.Equal("source_conflict", p.MissingReason));
        Assert.Empty(result.EvidenceIds);
    }

    [Fact]
    public void InvalidPointIdentityDoesNotProduceAReadyCase()
    {
        var result = Resolve(new CaseVerificationPoint(R17, Guid.Empty, 1, [Positive(D1)]));

        Assert.False(result.Ready);
        Assert.Empty(result.DefectIds);
        Assert.Empty(result.EvidenceIds);
    }

    [Fact]
    public void SnapshotCannotChangeAfterItsInputListsAreReused()
    {
        var item = new CaseVerificationEvidence(Guid.NewGuid(), Guid.NewGuid());
        var evidence = new List<CaseVerificationEvidence> { item };
        var sources = new List<CaseVerificationSource> { Positive(D1) with { Evidence = evidence } };
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, sources));
        evidence.Clear();
        sources.Clear();

        var point = Assert.Single(Assert.Single(result.Reports).Points);
        Assert.Equal(item, Assert.Single(Assert.Single(point.Sources).Evidence));
        Assert.True(result.Allows(CaseConclusionOutcome.Confirmed, [D1], [item.EvidenceId]));
    }

    [Theory]
    [InlineData("file")]
    [InlineData("result")]
    [InlineData("source")]
    public void TypedEvidenceCannotBeAnAliasForAnotherIdentifier(string kind)
    {
        var source = Positive(D1);
        var file = source.Evidence[0].FileId;
        var alias = kind switch { "file" => file, "result" => source.ResultId!.Value, _ => source.SourceId };
        var result = Resolve(new CaseVerificationPoint(R17, P1, 1, [source with { Evidence = [new(alias, file)] }]));

        Assert.False(result.Ready);
        Assert.Empty(result.EvidenceIds);
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], [alias]));
    }

    [Theory]
    [InlineData("case")]
    [InlineData("project")]
    [InlineData("route")]
    [InlineData("version")]
    public void MissingScopeCannotAuthorizeAConclusion(string missing)
    {
        var source = Negative();
        var result = CaseVerification.Resolve(missing == "case" ? Guid.Empty : Case,
            missing == "project" ? Guid.Empty : Project, missing == "route" ? Guid.Empty : Route,
            missing == "version" ? "  " : "case-1", [R17], [new(R17, P1, 1, [source])]);

        Assert.False(result.Ready);
        Assert.Empty(result.EvidenceIds);
        Assert.False(result.Allows(CaseConclusionOutcome.NoDefect, [], [source.Evidence[0].EvidenceId]));
        Assert.False(result.Allows(CaseConclusionOutcome.NeedsEvidence, [], []));
    }
}
