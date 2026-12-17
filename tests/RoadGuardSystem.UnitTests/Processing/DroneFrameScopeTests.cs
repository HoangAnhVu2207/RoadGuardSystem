using System.Text.Json;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed class DroneFrameScopeTests
{
    [Fact]
    public void FrameBelongsOnlyToItsVerifiedLegStripAndHalfOpenCue()
    {
        var legId = Guid.NewGuid();
        var segmentId = Guid.NewGuid();
        var plan = JsonSerializer.Serialize(new
        {
            legs = new[] { new { legId, fromM = 0, toM = 200, stripId = "CENTER" } },
            cells = new[] { new { sectionId = Guid.NewGuid(), sectionVersionId = Guid.NewGuid(),
                segmentId, stripId = "CENTER", range = new { fromM = 80, toM = 200 } } },
            projectionSrid = 32648,
            projectionLimits = new { maxCrossTrackM = 30, maxSampleDistanceM = 35, maxMeasureStepM = 35, branchAmbiguityM = 0 },
            measurePoints = new[] { new { measureM = 0, longitude = 106.499, latitude = 10.5 },
                new { measureM = 200, longitude = 106.501, latitude = 10.5 } }
        });
        var resolve = DroneClipTrack.ResolveFrames(new(Guid.NewGuid(), Guid.NewGuid(), legId, 1, plan, "[{\"fromM\":90,\"toM\":120}]"),
            [new(0, 1200, 10.5m, 106.499m), new(1200, 1500, 10.5m, 106.5m), new(1500, 1600, 10.5m, 106.5008m)]);
        Assert.Null(resolve(1199));
        Assert.Equal(segmentId, resolve(1200)?.SegmentId);
        Assert.Equal(segmentId, resolve(1499)?.SegmentId);
        Assert.Null(resolve(1500));
        Assert.Null(resolve(1600));
    }
}
