using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.Repositories.Implementations.Repairs;
using RoadGuardSystem.Repositories.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FastTrackOfflineLateClaimSourceTests
{
    [Fact]
    public void SignedAfterMustMatchExactAdmissionCaptureFileAndClaim()
    {
        var project = Guid.NewGuid(); var task = Guid.NewGuid(); var admission = Guid.NewGuid();
        var binding = Guid.NewGuid(); var actor = Guid.NewGuid(); var capture = Guid.NewGuid();
        var file = Guid.NewGuid(); var time = DateTimeOffset.Parse("2026-12-10T01:00:00Z");
        var checksum = new string('a', 64);
        var signed = new RepairFieldEvidenceData(capture, null, "AFTER", checksum, "image/jpeg", time,
            "POST_REPAIR_CAPTURE");
        var stored = OfflineEvidenceCaptureReference.Bind(Guid.NewGuid(), project, task, admission, binding,
            capture, actor, actor, null, file, Guid.NewGuid(), "AFTER", checksum, "image/jpeg", time, "{}", time);
        var claim = new RepairLateClaimEvidenceInput(file, checksum.ToUpperInvariant(), time);

        bool Matches(Guid sourceAdmission, RepairFieldEvidenceData declaration, RepairLateClaimEvidenceInput input) =>
            RepairLateClaimSource.MatchesSignedAfter(sourceAdmission, binding, declaration, stored, input);

        Assert.True(Matches(admission, signed, claim));
        Assert.False(Matches(Guid.NewGuid(), signed, claim));
        Assert.False(Matches(admission, signed with { CaptureOriginId = Guid.NewGuid() }, claim));
        Assert.False(Matches(admission, signed, claim with { FileId = Guid.NewGuid() }));
        Assert.False(Matches(admission, signed, claim with { ChecksumSha256 = new string('b', 64) }));
        Assert.False(Matches(admission, signed, claim with { CapturedAt = time.AddSeconds(1) }));
    }
}
