using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Repairs;

// Explicit result-acceptance policy. This never verifies original event time or grants execution.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FastTrackOfflineAcceptance(string Basis, bool EvidenceReviewed,
    bool OriginalTimeUnverifiedAcknowledged, bool AfterEvidenceConfirmed, bool AuthorizationWindowReviewed,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? TimingExceptionAcknowledged = null)
{
    public const string Policy = "FT_SIGNED_EVIDENCE_REVIEW_V1";
    public const string ReconciledPolicy = "FT_RECONCILED_EVIDENCE_REVIEW_V2";
    public bool IsValid(string decision, string reason) => decision == "ACCEPT" &&
        (Basis == Policy && TimingExceptionAcknowledged is null || Basis == ReconciledPolicy && TimingExceptionAcknowledged == true) &&
        EvidenceReviewed && OriginalTimeUnverifiedAcknowledged && AfterEvidenceConfirmed && AuthorizationWindowReviewed &&
        !string.IsNullOrWhiteSpace(reason) && reason.Trim().Count(char.IsLetterOrDigit) >= 10 && reason.Length <= 2000;
}

public sealed record FastTrackOfflineReviewContext(Guid ItemId, Guid AttemptId, Guid TaskId, Guid AssignmentId,
    Guid CrewId, Guid StartEffectId, Guid FinishEffectId, string StartHash, string FinishHash,
    Guid AuthorizationId, Guid EligibilityId, FastTrackOfflineAcceptance Acceptance,
    DateTimeOffset? VerifiedStart = null, DateTimeOffset? VerifiedFinish = null);

// Only checks retained server admission and declaration bounds; never establishes physical occurrence time.
public static class FastTrackOfflineAdmissionWindow
{
    public static bool Contains(DateTimeOffset from, DateTimeOffset to, DateTimeOffset startReceived,
        DateTimeOffset finishReceived, DateTimeOffset claimedStart, DateTimeOffset claimedFinish)
        => from < to && startReceived >= from && startReceived < to && finishReceived >= startReceived && finishReceived < to &&
            claimedStart >= from && claimedStart <= startReceived && claimedFinish >= claimedStart && claimedFinish <= finishReceived && claimedFinish < to;
}
