using System.Text;
using RoadGuardSystem.Services.Processing.Worker;
using Xunit;

namespace RoadGuardSystem.UnitTests.Processing;

public sealed class B6DroneGpsTests
{
    private static readonly AiWorkerVideoMetadata Video = new(1920, 1080, 3000, 0, 3000);

    [Fact]
    public void SidecarGapOfOneMillisecondSuppressesAllFlownEvidence()
    {
        var result = DroneClipGps.AssessSidecar(Video, Srt("""00:00:01,001"""));

        Assert.Equal("GPS_GAP", result.State);
        Assert.Equal("GPS_COVERAGE_GAP", result.Reason);
        Assert.Empty(result.Samples);
    }

    [Fact]
    public void NonAsciiTimestampRequiresReplacementTelemetry()
    {
        var result = DroneClipGps.AssessSidecar(Video, Srt("00:00:01,00\u0660"));

        Assert.Equal("SUPPLEMENT_REQUIRED", result.State);
        Assert.Equal("INVALID_TELEMETRY", result.Reason);
        Assert.Empty(result.Samples);
    }

    [Fact]
    public void ContinuousSidecarRetainsDistinctObservationsInTimelineOrder()
    {
        var result = DroneClipGps.AssessSidecar(Video, Srt("""00:00:01,000"""));

        Assert.Equal("PASSED", result.State);
        Assert.Null(result.Reason);
        Assert.Equal(new[] { 20m, 50m, 80m }, result.Samples.Select(sample => sample.Longitude));
    }

    [Fact]
    public void EmbeddedExtractorFailureIsRetriedWhileMissingStreamRequiresSupplement()
    {
        var failed = DroneClipGps.AssessEmbedded(Video, new("EXTRACTION_FAILED", 1, "fixture"));
        var missing = DroneClipGps.AssessEmbedded(Video, new("NO_SUBTITLE_STREAM", null, "fixture"));

        Assert.Equal("SYSTEM_RETRY", failed.State);
        Assert.Equal("SUPPLEMENT_REQUIRED", missing.State);
        Assert.Empty(failed.Samples);
        Assert.Empty(missing.Samples);
    }

    [Fact]
    public void EmbeddedTimelineCannotHideAOneMillisecondGap()
    {
        var result = DroneClipGps.AssessEmbedded(Video,
            new("EXTRACTED_VALID", 1, "fixture", Content: Srt("""00:00:01,001"""), VideoStartMs: 0, VideoEndMs: 3000));

        Assert.Equal("GPS_GAP", result.State);
        Assert.Empty(result.Samples);
    }

    [Fact]
    public void UnavailableVideoStartDoesNotGuessTheTimeline()
    {
        var result = DroneClipGps.AssessSidecar(Video with { StartMs = null }, Srt("""00:00:01,000"""));

        Assert.Equal("SYSTEM_ERROR", result.State);
        Assert.Equal("VIDEO_TIMELINE_UNAVAILABLE", result.Reason);
        Assert.Empty(result.Samples);
    }


    [Fact]
    public void PinnedMeasuresStayInTheirAssignedLeg()
    {
        var leg = Guid.NewGuid();
        var result = DroneClipTrack.Project(ProjectionSnapshot(leg), leg,
            [new(0, 1000, 10.8m, 106.7m), new(1000, 2000, 10.8m, 106.701m)]);

        Assert.Equal("PASSED", result.State);
        Assert.Equal(15m, Assert.Single(result.Flown).FromM);
        Assert.Equal(85m, Assert.Single(result.Flown).ToM);
    }

    [Fact]
    public void ProjectProfileIsRequiredBeforeGpsCanBecomeCoverage()
    {
        var result = DroneClipTrack.Project("{}", Guid.NewGuid(),
            [new(0, 1000, 10.8m, 106.7m), new(1000, 2000, 10.8m, 106.701m)]);

        Assert.Equal("SYSTEM_ERROR", result.State);
        Assert.Empty(result.Flown);
    }

    private static string ProjectionSnapshot(Guid leg) => System.Text.Json.JsonSerializer.Serialize(new
    {
        projectionSrid = 32648,
        measurePoints = new[] { new { measureM = 0, longitude = 106.7m, latitude = 10.8m },
            new { measureM = 100, longitude = 106.701m, latitude = 10.8m } },
        projectionLimits = new
        {
            maxCrossTrackM = 10,
            maxSampleDistanceM = 120,
            maxMeasureStepM = 120,
            branchAmbiguityM = 1
        },
        legs = new[] { new { legId = leg, fromM = 15m, toM = 85m } }
    });

    private static byte[] Srt(string secondCueStart) => Encoding.UTF8.GetBytes($"""
        1
        00:00:00,000 --> 00:00:01,000
        GPS(20,0)

        2
        {secondCueStart} --> 00:00:02,000
        GPS(50,0)

        3
        00:00:02,000 --> 00:00:03,000
        GPS(80,0)
        """);
}
