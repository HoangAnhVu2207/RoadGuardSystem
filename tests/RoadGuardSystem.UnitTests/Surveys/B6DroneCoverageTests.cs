using RoadGuardSystem.BusinessObjects.Surveys;
using Xunit;

namespace RoadGuardSystem.UnitTests.Surveys;

public sealed class B6DroneCoverageTests
{
    private static readonly DronePlanSection[] Sections =
    [
        new(Guid.NewGuid(), Guid.NewGuid(), new(0, 2600)),
        new(Guid.NewGuid(), Guid.NewGuid(), new(2600, 3400)),
        new(Guid.NewGuid(), Guid.NewGuid(), new(3400, 10000))
    ];

    private static readonly DroneRequiredCell[] Required = Sections.Select(section => Cell(section, "A")).ToArray();

    private static readonly DroneLegPlan[] Legs =
    [
        new(Guid.NewGuid(), "A", new(0, 3000)),
        new(Guid.NewGuid(), "A", new(3000, 6000)),
        new(Guid.NewGuid(), "A", new(6000, 9000)),
        new(Guid.NewGuid(), "A", new(9000, 10000))
    ];

    [Fact]
    public void FourLegs_CrossUnevenSections_CountMiddleOnce()
    {
        var second = Evidence(Legs[1], new DroneInterval(2900, 6100));
        var result = DroneCoverage.Calculate(Required, Legs, [second, Evidence(Legs[0]), second,
            Evidence(Legs[2]), Evidence(Legs[3])]);

        Assert.True(DroneMissionPlan.ValidatePlan(Sections, Required, Legs).IsValid);
        Assert.Equal(800m, result.Cells.Single(cell => cell.Cell.SectionId == Sections[1].SectionId).CoveredM);
        Assert.Equal(10000m, result.RequiredM);
        Assert.Equal(10000m, result.CoveredM);
        Assert.Equal(10000m, result.RoadCoveredM);
        Assert.Empty(result.MissingLegIds);
        Assert.False(result.Complete);
    }

    [Fact]
    public void OneValidClipLeavesThreeMissingLegs()
    {
        var result = DroneCoverage.Calculate(Required, Legs, [Evidence(Legs[0], new DroneInterval(0, 5000))]);

        Assert.Equal(3000m, result.CoveredM);
        Assert.Equal(Legs.Skip(1).Select(leg => leg.LegId), result.MissingLegIds);
    }

    [Fact]
    public void ExcludedClipAndSpatialGapHaveDifferentCoverage()
    {
        var valid = new[] { Evidence(Legs[0]), Evidence(Legs[1]), Evidence(Legs[3]) };
        var timeFailure = DroneCoverage.Calculate(Required, Legs, valid);
        var spatialGap = DroneCoverage.Calculate(Required, Legs,
            [.. valid, Evidence(Legs[2], new DroneInterval(6000, 6200), new DroneInterval(6500, 9000))]);

        Assert.Equal(7000m, timeFailure.CoveredM);
        Assert.Equal(Legs[2].LegId, Assert.Single(timeFailure.MissingLegIds));
        Assert.Equal(9700m, spatialGap.CoveredM);
        Assert.Equal(new DroneInterval(6200, 6500), Assert.Single(spatialGap.Cells.SelectMany(cell => cell.Missing)));
        Assert.Empty(spatialGap.MissingLegIds);
    }

    [Fact]
    public void AOneCentimetreGapStaysMissing()
    {
        var result = DroneCoverage.Calculate(Required, Legs, [.. Legs.Take(3).Select(leg => Evidence(leg)),
            Evidence(Legs[3], new DroneInterval(9000, 9999.99m))]);

        Assert.Equal(9999.99m, result.CoveredM);
        Assert.Equal(new DroneInterval(9999.99m, 10000), Assert.Single(result.Cells.SelectMany(cell => cell.Missing)));
        Assert.False(result.Complete);
    }

    [Fact]
    public void TwoRequiredStripsCountStripMetresButRoadNeedsBoth()
    {
        var extra = Required[1] with { StripId = "B" };
        var secondStripLeg = new DroneLegPlan(Guid.NewGuid(), "B", extra.Range);
        var firstStrip = Legs.Select(leg => Evidence(leg)).ToArray();
        var result = DroneCoverage.Calculate([.. Required, extra], [.. Legs, secondStripLeg], firstStrip);

        Assert.Equal(10800m, result.RequiredM);
        Assert.Equal(10000m, result.CoveredM);
        Assert.Equal(9200m, result.RoadCoveredM);
        Assert.Equal(extra.Range, Assert.Single(result.Cells.Single(cell => cell.Cell == extra).Missing));
        Assert.True(DroneMissionPlan.ValidatePlan(Sections, [.. Required, extra], [.. Legs, secondStripLeg]).IsValid);
        Assert.Contains(DroneMissionPlan.ValidatePlan(Sections, [.. Required, extra], Legs).Errors,
            issue => issue.Code == "unassigned_required_interval" && issue.StripId == "B");

        var bothStrips = DroneCoverage.Calculate([.. Required, extra], [.. Legs, secondStripLeg],
            [.. firstStrip, Evidence(secondStripLeg)]);
        Assert.Equal(10800m, bothStrips.CoveredM);
        Assert.Equal(10000m, bothStrips.RoadCoveredM);
    }

    [Fact]
    public void WidthProofCannotCoverUnflownMetresOrAnotherCell()
    {
        var clip = Evidence(Legs[0], new DroneInterval(0, 2400), new DroneInterval(2600, 3000)) with
        {
            WidthProofs = [new(Required[0], new(0, 2600)),
                new(Required[1] with { SectionVersionId = Guid.NewGuid() }, new(2600, 3000))]
        };
        var result = DroneCoverage.Calculate(Required, Legs, [clip]);

        Assert.Equal(2400m, result.RoadWidthCoveredM);
        Assert.Equal(new DroneInterval(2400, 2600), Assert.Single(result.Cells[0].Missing));
        Assert.Equal(new DroneInterval(2600, 3000), Assert.Single(result.PendingWidth).Range);
    }

    [Fact]
    public void WidthConfirmationClosesOnlyItsCurrentClipAndInterval()
    {
        var clips = Legs.Select(leg => Evidence(leg) with
        {
            WidthProofs = Required.Select(cell => new DroneWidthProof(cell, cell.Range)).ToArray()
        }).ToArray();
        var fullyConfirmed = DroneCoverage.Calculate(Required, Legs, clips);
        Assert.True(fullyConfirmed.Complete);
        Assert.Equal(10000m, fullyConfirmed.RoadWidthCoveredM);

        var replacement = Evidence(Legs[1]) with
        {
            WidthProofs = [new(Required[1], new(3000, 3200)), new(Required[2], Required[2].Range)]
        };
        var needsReview = DroneCoverage.Calculate(Required, Legs, [clips[0], replacement, clips[2], clips[3]]);

        Assert.Equal(10000m, needsReview.CoveredM);
        Assert.Equal(9800m, needsReview.RoadWidthCoveredM);
        var pending = Assert.Single(needsReview.PendingWidth);
        Assert.Equal(replacement.ClipId, pending.ClipId);
        Assert.Equal(Required[1], pending.Cell);
        Assert.Equal(new DroneInterval(3200, 3400), pending.Range);
        Assert.False(needsReview.Complete);
    }

    [Fact]
    public void SupplementEvidenceSurvivesPrimaryClipRevocation()
    {
        var supplement = new DroneLegPlan(Guid.NewGuid(), "A", new(6200, 6300));
        var primary = Evidence(Legs[2], new DroneInterval(6000, 6200), new DroneInterval(6300, 9000));
        var others = new[] { Evidence(Legs[0]), Evidence(Legs[1]), Evidence(Legs[3]) };
        var supplementEvidence = Evidence(supplement);
        Assert.Equal(9900m, DroneCoverage.Calculate(Required, Legs, [.. others, primary]).CoveredM);

        var patched = DroneCoverage.Calculate(Required, [.. Legs, supplement], [.. others, primary, supplementEvidence]);
        Assert.Equal(10000m, patched.CoveredM);

        var revoked = DroneCoverage.Calculate(Required, [.. Legs, supplement], [.. others, supplementEvidence]);
        Assert.Equal(7100m, revoked.CoveredM);
        Assert.Equal(Legs[2].LegId, Assert.Single(revoked.MissingLegIds));
    }

    [Fact]
    public void ConflictingCurrentRevisionsAndCrossLegClipReuseDoNotCount()
    {
        var first = Evidence(Legs[0]);
        var sourceReused = first with { LegId = Legs[1].LegId };
        var staleAndReplacement = DroneCoverage.Calculate(Required, Legs, [first, Evidence(Legs[0])]);
        var crossLegReuse = DroneCoverage.Calculate(Required, Legs, [first, sourceReused]);

        Assert.Equal(0m, staleAndReplacement.CoveredM);
        Assert.Equal(0m, crossLegReuse.CoveredM);
    }

    [Fact]
    public void PlanRejectsDuplicateOverlongEmptyAndMissingAssignments()
    {
        var overlong = Legs[0] with { Range = new(0, 3000.01m) };
        var duplicate = Legs[1] with { LegId = Legs[0].LegId };
        var empty = Legs[3] with { Range = new(9000, 9000) };
        var result = DroneMissionPlan.ValidatePlan(Sections, Required, [overlong, duplicate, empty]);

        Assert.False(result.IsValid);
        Assert.Contains(result.Errors, issue => issue.Code == "duplicate_leg_id");
        Assert.Contains(result.Errors, issue => issue.Code == "leg_too_long");
        Assert.Contains(result.Errors, issue => issue.Code == "invalid_leg");
        Assert.Contains(result.Errors, issue => issue.Code == "unassigned_required_interval");
    }

    [Fact]
    public void PlanRejectsMissingStripOrConflictingRequiredCells()
    {
        var missingSection = DroneMissionPlan.ValidatePlan(Sections, [Required[0], Required[2]], Legs);
        var conflictingSegment = Required[1] with { SegmentId = Guid.NewGuid(), Range = new(2800, 3400) };
        var conflictingCells = DroneMissionPlan.ValidatePlan(Sections, [.. Required, conflictingSegment], Legs);

        Assert.Contains(missingSection.Errors, issue => issue.Code == "missing_required_strip" && issue.SectionId == Sections[1].SectionId);
        Assert.Contains(conflictingCells.Errors, issue => issue.Code == "conflicting_required_cells");
    }

    [Fact]
    public void PlanAllowsOverlappingLegsWithExclusiveWorkAndRejectsRedundantOrWrongStrip()
    {
        var section = Sections[0] with { Range = new(0, 4000) };
        var cell = Cell(section, "A");
        DroneLegPlan first = new(Guid.NewGuid(), "A", new(0, 2500));
        DroneLegPlan second = new(Guid.NewGuid(), "A", new(2000, 4000));
        DroneLegPlan redundant = new(Guid.NewGuid(), "A", new(2100, 2200));
        DroneLegPlan wrong = new(Guid.NewGuid(), "B", new(2100, 2200));

        Assert.True(DroneMissionPlan.ValidatePlan([section], [cell], [first, second]).IsValid);
        var invalid = DroneMissionPlan.ValidatePlan([section], [cell], [first, second, redundant, wrong]);
        Assert.Contains(invalid.Errors, issue => issue.Code == "redundant_leg" && issue.LegId == redundant.LegId);
        Assert.Contains(invalid.Errors, issue => issue.Code == "leg_outside_strip" && issue.LegId == wrong.LegId);
    }

    [Fact]
    public void BoundaryPointUsesFollowingCellAndFinalPointUsesFinalCell()
    {
        Assert.Equal(Required[1], DroneMissionPlan.CellAt(Required, "A", 2600));
        Assert.Equal(Required[2], DroneMissionPlan.CellAt(Required, "A", 10000));
        Assert.Null(DroneMissionPlan.CellAt([.. Required, Required[1] with { StripId = "B" }], "B", 3400));
    }

    private static DroneRequiredCell Cell(DronePlanSection section, string strip) =>
        new(section.SectionId, section.SectionVersionId, Guid.NewGuid(), strip, section.Range);

    private static DroneClipEvidence Evidence(DroneLegPlan leg, params DroneInterval[] ranges) =>
        new(leg.LegId, Guid.NewGuid(), ranges.Length == 0 ? [leg.Range] : ranges, []);
}
