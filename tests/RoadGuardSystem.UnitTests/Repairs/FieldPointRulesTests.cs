using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FieldPointRulesTests
{
    [Fact]
    public void OptionalSourceDecisionPinsPreserveExactLegacyJsonWhenOmitted()
    {
        var origin = Guid.Parse("57324c2c-29b1-4335-836f-10bf4a9c582c");
        var input = new RoadGuardSystem.Repositories.Inspections.FieldDiscoveryDecisionInput(origin, "KEEP_NEW", "source", null);
        var json = new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web);
        Assert.Equal("{\"originId\":\"57324c2c-29b1-4335-836f-10bf4a9c582c\",\"decision\":\"KEEP_NEW\",\"reason\":\"source\",\"defectId\":null}",
            System.Text.Json.JsonSerializer.Serialize(input, json));
        var pinned = input with { PreviousPointConfirmationId = Guid.NewGuid() };
        Assert.Equal(pinned, System.Text.Json.JsonSerializer.Deserialize<RoadGuardSystem.Repositories.Inspections.FieldDiscoveryDecisionInput>(
            System.Text.Json.JsonSerializer.Serialize(pinned, json), json));
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 20, 0, 0, 0, TimeSpan.Zero);
    private static readonly FieldPointEvidenceContext Context = new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid());
    private static FieldPointEvidenceFacts Photo(FieldPointEvidencePurpose purpose) => new(Guid.NewGuid(), Guid.NewGuid(),
        Context.ProjectId, Context.ParentTaskId, Context.AssignmentId, Context.PointId, Context.CrewId, purpose,
        Guid.NewGuid().ToString("N") + Guid.NewGuid().ToString("N"), "version", true);
    private static FieldPointEvidenceFacts[] Photos(int before, int measurement, int after)
        => Enumerable.Range(0, before).Select(_ => Photo(FieldPointEvidencePurpose.Before))
            .Concat(Enumerable.Range(0, measurement).Select(_ => Photo(FieldPointEvidencePurpose.Measurement)))
            .Concat(Enumerable.Range(0, after).Select(_ => Photo(FieldPointEvidencePurpose.After))).ToArray();

    [Fact]
    public void NewlyDiscoveredAndRetriedPointsInheritOneOriginalExpiryWithoutRenewal()
    {
        var origin = Guid.NewGuid();
        var early = FieldPointWindow.Inherit(origin, Start, Start.AddHours(24), Start, Start.AddHours(48));
        var later = FieldPointWindow.Inherit(origin, Start, Start.AddHours(24), Start.AddHours(23), Start.AddHours(47));
        Assert.Equal(early.ExpiresAt, later.ExpiresAt);
        Assert.Equal(origin, later.ParentStartOriginId);
        Assert.True(later.Allows(Start.AddHours(23)));
        Assert.False(later.Allows(Start.AddHours(24)));
        Assert.False(later.Allows(Start.AddHours(22)));
        Assert.False(early.Allows(Start.AddTicks(-1)));
    }

    [Fact]
    public void EarlierGrantExpiryWinsAndUnknownOrNonOverlappingWindowsCannotAuthorize()
    {
        var origin = Guid.NewGuid();
        var window = FieldPointWindow.Inherit(origin, Start, Start.AddHours(24), Start, Start.AddHours(4));
        Assert.Equal(Start.AddHours(4), window.ExpiresAt);
        Assert.False(window.Allows(Start.AddHours(4)));
        Assert.Throws<ArgumentException>(() => FieldPointWindow.Inherit(Guid.Empty, Start, Start.AddHours(24), Start, Start.AddHours(4)));
        Assert.Throws<ArgumentException>(() => FieldPointWindow.Inherit(origin, default, Start.AddHours(24), Start, Start.AddHours(4)));
        Assert.Throws<ArgumentException>(() => FieldPointWindow.Inherit(origin, Start, Start.AddHours(25), Start, Start.AddHours(48)));
        Assert.Throws<ArgumentException>(() => FieldPointWindow.Inherit(origin, Start, Start.AddHours(24), Start.AddHours(24), Start.AddHours(48)));
    }

    [Fact]
    public void StartAndReviewRequireThreeSeparateVerifiedSetsAtTheirOwnStage()
    {
        Assert.Empty(FieldPointEvidenceRules.MissingForStart(Context, Photos(3, 3, 0)));
        Assert.Empty(FieldPointEvidenceRules.MissingForReview(Context, Photos(5, 5, 5)));
        Assert.Contains("POINT_MEASUREMENT_COUNT_INVALID", FieldPointEvidenceRules.MissingForStart(Context, Photos(3, 2, 0)));
        Assert.Contains("POINT_AFTER_COUNT_INVALID", FieldPointEvidenceRules.MissingForReview(Context, Photos(3, 3, 2)));
        Assert.Contains("POINT_AFTER_BEFORE_START", FieldPointEvidenceRules.MissingForStart(Context, Photos(3, 3, 3)));
        Assert.Contains("POINT_BEFORE_COUNT_INVALID", FieldPointEvidenceRules.MissingForReview(Context, Photos(6, 3, 3)));
    }

    [Fact]
    public void AFileCannotCountTwiceOrMoveBetweenPointsAndPendingBytesAreNotVerified()
    {
        var photos = Photos(3, 3, 3); var original = photos[0];
        photos[3] = original with { Purpose = FieldPointEvidencePurpose.Measurement };
        Assert.Contains("POINT_EVIDENCE_DUPLICATE", FieldPointEvidenceRules.MissingForReview(Context, photos));
        photos = Photos(3, 3, 3);
        photos[3] = photos[3] with { ChecksumSha256 = photos[0].ChecksumSha256.ToUpperInvariant() };
        Assert.Contains("POINT_EVIDENCE_DUPLICATE", FieldPointEvidenceRules.MissingForReview(Context, photos));
        photos = Photos(3, 3, 3);
        photos[0] = photos[0] with { PointId = Guid.NewGuid(), ActualUploaderId = Guid.NewGuid(), Verified = false };
        var missing = FieldPointEvidenceRules.MissingForReview(Context, photos);
        Assert.Contains("POINT_EVIDENCE_SCOPE_MISMATCH", missing);
        Assert.Contains("POINT_EVIDENCE_PENDING", missing);
    }

    [Fact]
    public void MalformedMetadataAndOversizedSelectionAreRejectedWithoutChangingLegacyPurposes()
    {
        var photos = Photos(3, 3, 3); photos[0] = photos[0] with { Purpose = (FieldPointEvidencePurpose)99 };
        Assert.Throws<ArgumentException>(() => FieldPointEvidenceRules.MissingForReview(Context, photos));
        Assert.Throws<ArgumentException>(() => FieldPointEvidenceRules.MissingForReview(Context, Photos(6, 5, 5)));
        Assert.Equal(3, (byte)RepairEvidencePurpose.Safety);
    }
}
