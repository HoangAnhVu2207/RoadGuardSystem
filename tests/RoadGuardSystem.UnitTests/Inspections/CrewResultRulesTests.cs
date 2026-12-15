using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Inspections;

public sealed class CrewResultRulesTests
{
    private static readonly DateTimeOffset PerformedAt = new(2026, 12, 14, 8, 0, 0, TimeSpan.Zero);
    private static readonly CrewResultCoordinate RouteStart = new(0, 0);
    private static readonly CrewResultCoordinate RouteEnd = new(0, 0.01);
    private static readonly CrewResultGps ValidGps = new(0, 0.005, 0);

    [Theory]
    [InlineData("OBSERVATION", 3, 0, null)]
    [InlineData("OBSERVATION", 2, 0, "photo_set_incomplete")]
    [InlineData("VERIFICATION", 3, 0, null)]
    [InlineData("VERIFICATION", 2, 0, "photo_set_incomplete")]
    [InlineData("FAST_TRACK", 4, 2, "photo_set_incomplete")]
    [InlineData("NORMAL", 2, 4, "photo_set_incomplete")]
    [InlineData("NORMAL", 4, 5, null)]
    [InlineData("OBSERVATION", 5, 0, null)]
    [InlineData("OBSERVATION", 6, 0, "photo_set_incomplete")]
    [InlineData("VERIFICATION", 5, 0, null)]
    [InlineData("VERIFICATION", 6, 0, "photo_set_incomplete")]
    [InlineData("FAST_TRACK", 5, 5, null)]
    [InlineData("FAST_TRACK", 6, 3, "photo_set_incomplete")]
    [InlineData("FAST_TRACK", 3, 6, "photo_set_incomplete")]
    [InlineData("NORMAL", 5, 5, null)]
    [InlineData("NORMAL", 6, 3, "photo_set_incomplete")]
    [InlineData("NORMAL", 3, 6, "photo_set_incomplete")]
    public void CountsEachRequiredPhotoPhaseSeparately(string kind, int before, int after, string? error)
    {
        var input = Result(kind) with { Before = Photos(before), After = Photos(after) };

        Assert.Equal(error, CrewResultRules.Validate(input).ErrorCode);
    }

    [Theory]
    [InlineData("file")]
    [InlineData("capture")]
    [InlineData("checksum")]
    [InlineData("scope")]
    public void RejectsAPhotoDuplicatedAcrossPhasesOrFromOutsideThisResult(string duplicate)
    {
        var input = Result("NORMAL");
        var first = input.Before[0];
        var after = input.After[0];
        var invalidPhoto = duplicate switch
        {
            "file" => after with { FileId = first.FileId },
            "capture" => after with { CaptureOriginId = first.CaptureOriginId },
            "checksum" => after with { ChecksumSha256 = first.ChecksumSha256.ToUpperInvariant() },
            "scope" => after with { MatchesResultScope = false },
            _ => throw new ArgumentOutOfRangeException(nameof(duplicate))
        };

        Assert.Equal("photo_set_incomplete", CrewResultRules.Validate(input with
        {
            After = [invalidPhoto, .. input.After.Skip(1)]
        }).ErrorCode);
    }

    [Fact]
    public void RepeatingCaptureWithinOnePhaseCannotCompleteAPhotoSet()
    {
        var input = Result("OBSERVATION");

        Assert.Equal("photo_set_incomplete", CrewResultRules.Validate(input with
        {
            Before = [input.Before[0], input.Before[1], input.Before[1]]
        }).ErrorCode);
    }

    [Theory]
    [InlineData(0d, null)]
    [InlineData(60d, null)]
    [InlineData(60.01, "gps_invalid")]
    [InlineData(-0.01, "gps_invalid")]
    [InlineData(null, "gps_invalid")]
    [InlineData(double.NaN, "gps_invalid")]
    public void RequiresValidAccuracyForTheOriginalPoint(double? accuracy, string? error)
    {
        var input = Result("OBSERVATION") with { Point = ValidGps with { AccuracyMeters = accuracy } };

        Assert.Equal(error, CrewResultRules.Validate(input).ErrorCode);
    }

    [Theory]
    [InlineData(91, 0)]
    [InlineData(0, -181)]
    [InlineData(double.NaN, 20)]
    public void RejectsCoordinatesOutsideWgs84(double latitude, double longitude)
    {
        var input = Result("OBSERVATION") with { Point = new(latitude, longitude, 1) };

        Assert.Equal("gps_invalid", CrewResultRules.Validate(input).ErrorCode);
    }

    [Fact]
    public void VerificationRequiresGpsForEachBeforePhoto()
    {
        var input = Result("VERIFICATION");
        var withoutGps = input.Before[1] with { Gps = null };

        Assert.Equal("gps_invalid", CrewResultRules.Validate(input with
        {
            Before = [input.Before[0], withoutGps, input.Before[2]]
        }).ErrorCode);
    }

    [Theory]
    [InlineData(60, 0.005, null)]
    [InlineData(60.01, 0.005, "gps_invalid")]
    [InlineData(20, 0, null)]
    [InlineData(20, 0.01, null)]
    [InlineData(0, -0.000009, "gps_invalid")]
    [InlineData(0, 0.010009, "gps_invalid")]
    public void NewDefectMustBeWithinEndpointCutsAndSixtyMetresOfCenterline(
        double northMetres, double longitude, string? error)
    {
        var input = Result("OBSERVATION") with
        {
            IsNewDefect = true,
            Point = new(DegreesAtEquator(northMetres), longitude, 3)
        };

        Assert.Equal(error, CrewResultRules.Validate(input).ErrorCode);
    }

    [Fact]
    public void UsesTheNearestSegmentOfThePinnedRoute()
    {
        var input = Result("OBSERVATION") with
        {
            IsNewDefect = true,
            Point = new(0.005, 0.01, 3),
            PinnedRoute = [RouteStart, RouteEnd, new(0.01, 0.01)]
        };

        Assert.Null(CrewResultRules.Validate(input).ErrorCode);
    }

    [Fact]
    public void NewDefectCannotBeAcceptedWhenPinnedGeometryIsUnavailable()
    {
        var input = Result("OBSERVATION") with { IsNewDefect = true, PinnedRoute = [RouteStart, RouteStart] };

        Assert.Equal("gps_invalid", CrewResultRules.Validate(input).ErrorCode);
    }

    [Theory]
    [InlineData(60, false, null)]
    [InlineData(60.01, true, null)]
    [InlineData(120, true, null)]
    [InlineData(120.01, false, "normal_photo_outside")]
    public void NormalAppliesDistanceBandsToEachAfterPhotoAgainstTheAssignedTarget(
        double offsetMetres, bool warned, string? error)
    {
        var input = Result("NORMAL");
        var movedPhoto = input.After[1] with { Gps = ValidGps with { Latitude = DegreesAtEquator(offsetMetres) } };

        var validation = CrewResultRules.Validate(input with { After = [input.After[0], movedPhoto, input.After[2]] });

        Assert.Equal(error, validation.ErrorCode);
        if (warned)
        {
            var warning = Assert.Single(validation.NormalWarnings);
            Assert.Equal(movedPhoto.FileId, warning.FileId);
            Assert.Equal(offsetMetres, warning.DistanceMeters, precision: 6);
        }
        else
        {
            Assert.Empty(validation.NormalWarnings);
        }
    }

    [Fact]
    public void NormalRequiresValidGpsForEachAfterPhoto()
    {
        var input = Result("NORMAL");
        var invalidPhoto = input.After[1] with { Gps = ValidGps with { AccuracyMeters = 60.01 } };

        Assert.Equal("gps_invalid", CrewResultRules.Validate(input with
        {
            After = [input.After[0], invalidPhoto, input.After[2]]
        }).ErrorCode);
    }

    [Fact]
    public void FastTrackRequiresGpsBeforeAndAcceptsAfterPhotosWithoutGps()
    {
        var input = Result("FAST_TRACK") with { IsNewDefect = true, After = Photos(3, withGps: false) };

        Assert.Null(CrewResultRules.Validate(input).ErrorCode);
    }

    [Theory]
    [InlineData(false, 0, null, null)]
    [InlineData(true, 0, null, "policy_mismatch")]
    [InlineData(false, -61, null, "validation_error")]
    [InlineData(false, 60, null, "validation_error")]
    [InlineData(false, 30, 30, "validation_error")]
    public void FastTrackStartMustUseThePinnedRevisionAndPrecedeAllExclusiveDeadlines(
        bool wrongRevision, int startOffset, int? policyEndOffset, string? error)
    {
        var input = Result("FAST_TRACK");
        var context = input.FastTrack!;
        var revision = context.PinnedRevision with
        {
            ValidUntil = policyEndOffset is { } seconds ? PerformedAt.AddSeconds(seconds) : null
        };
        var validation = CrewResultRules.Validate(input with
        {
            FastTrack = context with
            {
                PinnedRevision = revision,
                SubmittedRevisionId = wrongRevision ? Guid.NewGuid() : revision.RevisionId,
                PerformedAt = PerformedAt.AddSeconds(startOffset)
            }
        });

        Assert.Equal(error, validation.ErrorCode);
    }

    [Theory]
    [InlineData("2.99", true, null, "PASS")]
    [InlineData("3.00", true, "validation_error", "OPENING")]
    [InlineData("2.99", false, "validation_error", "CHECKLIST")]
    public void FastTrackAppliesThePinnedCrackThresholdAndChecklist(
        string openingMm, bool safe, string? error, string reason)
    {
        var input = Result("FAST_TRACK");
        var context = input.FastTrack!;
        var validation = CrewResultRules.Validate(input with
        {
            FastTrack = context with
            {
                Code = "LONGITUDINAL_CRACK",
                Measurements = new(LengthM: "1.2", MaxOpeningMm: openingMm, Checklist: Checks(safe))
            }
        });

        Assert.Equal(error, validation.ErrorCode);
        Assert.Equal(reason, validation.FastTrackEvaluation?.Reason);
    }

    [Fact]
    public void FastTrackDoesNotTrustSuppliedPotholeVolume()
    {
        var input = Result("FAST_TRACK");
        var context = input.FastTrack!;
        var validation = CrewResultRules.Validate(input with
        {
            FastTrack = context with { Measurements = context.Measurements with { VolumeM3 = "0.000001000" } }
        });

        Assert.Equal("validation_error", validation.ErrorCode);
        Assert.Equal("VOLUME_MISMATCH", validation.FastTrackEvaluation?.Reason);
        Assert.Equal("0.006000000", validation.FastTrackEvaluation?.VolumeM3);
    }

    private static CrewResultValidationInput Result(string kind) => new(kind, Photos(3),
        kind is "NORMAL" or "FAST_TRACK" ? Photos(3) : [],
        Point: kind is "OBSERVATION" or "FAST_TRACK" ? ValidGps : null,
        PinnedRoute: [RouteStart, RouteEnd], NormalTarget: new(0, 0.005), FastTrack: FastTrack());

    private static CrewResultPhoto[] Photos(int count, bool withGps = true) =>
        Enumerable.Range(0, count).Select(_ => new CrewResultPhoto(Guid.NewGuid(), Guid.NewGuid(),
            $"abc{Guid.NewGuid():N}".PadRight(64, '0'), withGps ? ValidGps : null)).ToArray();

    private static CrewResultFastTrack FastTrack()
    {
        var revision = new ProjectFastTrackPolicyRevision(Guid.NewGuid(), 1, PerformedAt.AddMinutes(-1),
        [
            new("POTHOLE", "CONDITIONAL", CheckIds: ["SAFE"], MethodRef: "patch",
                MaxLengthMm: 500, MaxWidthMm: 300, MaxDepthMm: 40, MaxVolumeM3: "0.006000000"),
            new("LONGITUDINAL_CRACK", "CONDITIONAL", MaxOpeningMmExclusive: "3.00",
                CheckIds: ["SAFE"], MethodRef: "seal")
        ],
        [new("patch", "Method"), new("seal", "Method")], null);

        return new(revision, revision.RevisionId, "POTHOLE",
            new(500, 300, 40, VolumeM3: "0.006000000", Checklist: Checks(true)),
            PerformedAt, PerformedAt.AddMinutes(1));
    }

    private static Dictionary<string, bool?> Checks(bool safe) => new() { ["SAFE"] = safe };

    // The meridional arc of one degree on a sphere of radius 6,371,008.8 m.
    private static double DegreesAtEquator(double metres) => metres / 111_195.0802335329;
}
