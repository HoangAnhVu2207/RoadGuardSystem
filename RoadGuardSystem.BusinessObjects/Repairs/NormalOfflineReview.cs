using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalOfflineAcceptance(string Basis, bool EvidenceReviewed,
    bool OriginalTimeUnverifiedAcknowledged, bool AfterEvidenceConfirmed)
{
    public const string Policy = "NORMAL_OFFLINE_EVIDENCE_V1";
    public bool IsValid(string decision, string reason) => decision == "ACCEPT" && Basis == Policy &&
        EvidenceReviewed && OriginalTimeUnverifiedAcknowledged && AfterEvidenceConfirmed &&
        !string.IsNullOrWhiteSpace(reason) && reason.Trim().Count(char.IsLetterOrDigit) >= 10 && reason.Length <= 2000;
}

// Repository supplies this only after validating retained signed admission and exact current evidence.
public sealed record NormalOfflineReviewContext(Guid ItemId, Guid AttemptId, Guid TaskId, Guid AssignmentId,
    Guid CrewId, Guid StartEffectId, Guid FinishEffectId, string StartHash, string FinishHash,
    NormalOfflineAcceptance Acceptance);
