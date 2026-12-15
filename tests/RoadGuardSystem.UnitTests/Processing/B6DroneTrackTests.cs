using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed class B6DroneTrackTests
{
    private static readonly DroneProjectionLimits Limits = new(2, 100, 200, 0.5);
    private static readonly DroneRouteVertex[] Straight = [new(0, 0, 0), new(1000, 1000, 0)];

    [Fact]
    public void ProjectionInterpolatesPinnedMeasuresAndUnionsReversals()
    {
        DroneRouteVertex[] route = [new(50, 0, 0), new(150, 50, 0), new(450, 150, 0)];
        DroneTrackSample[] track = [new(25, 0), new(50, 0), new(75, 0), new(25, 0), new(0, 0)];

        var projected = DroneTrackProjector.Project(route, track, Limits);

        Assert.Equal([new DroneInterval(50, 225)], projected);
    }

    [Fact]
    public void AContinuousTrackCanTraverseAConnectedBend()
    {
        DroneRouteVertex[] route = [new(0, 0, 0), new(60, 60, 0), new(120, 60, 60)];
        DroneTrackSample[] track = [new(0, 0), new(50, 0), new(60, 0), new(60, 10), new(60, 60)];

        Assert.Equal([new DroneInterval(0, 120)], DroneTrackProjector.Project(route, track, Limits));
    }

    [Fact]
    public void AChordAcrossABendCannotFillTheUnobservedRoute()
    {
        DroneRouteVertex[] route = [new(0, 0, 0), new(60, 60, 0), new(120, 60, 60)];
        DroneTrackSample[] track = [new(0, 0), new(60, 60)];

        Assert.Empty(DroneTrackProjector.Project(route, track, Limits));
    }

    [Fact]
    public void LargePositionJumpLeavesExactSpatialHole()
    {
        DroneTrackSample[] track = [new(100, 0), new(200, 0), new(500, 0), new(600, 0)];

        var projected = DroneTrackProjector.Project(Straight, track, Limits);

        Assert.Equal([new DroneInterval(100, 200), new DroneInterval(500, 600)], projected);
    }

    [Fact]
    public void LargeMeasureJumpCannotBeBridgedBySpatialProximity()
    {
        DroneRouteVertex[] route = [new(0, 0, 0), new(1000, 100, 0)];
        DroneTrackSample[] track = [new(10, 0), new(50, 0)];

        Assert.Empty(DroneTrackProjector.Project(route, track, Limits));
    }

    [Theory]
    [InlineData(10, 15)]
    [InlineData(double.NaN, 0)]
    public void UnprojectableSampleBreaksPairing(double x, double y)
    {
        DroneTrackSample[] track = [new(0, 0), new(x, y), new(20, 0)];

        Assert.Empty(DroneTrackProjector.Project(Straight, track, Limits));
    }

    [Fact]
    public void CrossingUsesTheOnlyBranchContinuousWithBothNeighbors()
    {
        DroneRouteVertex[] route =
        [
            new(0, -50, 0), new(100, 50, 0), new(170, 0, -50), new(270, 0, 50)
        ];
        DroneTrackSample[] track = [new(-20, 0), new(-10, 0), new(0, 0), new(10, 0), new(20, 0)];

        Assert.Equal([new DroneInterval(30, 70)], DroneTrackProjector.Project(route, track, Limits));
    }

    [Fact]
    public void BranchCrossingSampleIsAmbiguousEvenInsideAnAssignedSpan()
    {
        DroneRouteVertex[] route =
        [
            new(0, -50, 0), new(100, 50, 0), new(170, 0, -50), new(270, 0, 50)
        ];
        DroneTrackSample[] track = [new(-20, 0), new(-10, 0), new(0, 0), new(0, 10), new(0, 20)];

        var projected = DroneTrackProjector.Project(route, track, Limits);

        Assert.Equal([new DroneInterval(30, 40), new DroneInterval(230, 240)], projected);
    }

    [Fact]
    public void InvalidRouteOrUnconfiguredLimitsCannotProduceCoverage()
    {
        Assert.Throws<ArgumentException>(() => DroneTrackProjector.Project(
            [new(0, 0, 0), new(0, 10, 0)], [new(0, 0), new(10, 0)], Limits));
        Assert.Throws<ArgumentException>(() => DroneTrackProjector.Project(
            [new(0, 0, 0), new(10, 0, 0)], [new(0, 0), new(10, 0)], Limits));
        Assert.Throws<ArgumentException>(() => DroneTrackProjector.Project(
            Straight, [new(0, 0), new(10, 0)], Limits with { MaxCrossTrackM = double.NaN }));
    }
}
