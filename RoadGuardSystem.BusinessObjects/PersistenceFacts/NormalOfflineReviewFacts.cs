using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;

public sealed record NormalOfflineReviewDecisionFact(Guid ReviewId, string Basis, Guid ActorId, string Role, Guid ResponsibilityProjectId,
    DateTimeOffset ReviewedAt, string Reason, NormalOfflineAcceptance Confirmations, Guid ItemId, Guid TaskId,
    Guid BindingId, Guid AssignmentId, Guid AttemptId, Guid IntakeLinkId, Guid SubmissionId, int SubmissionRevision,
    string SubmissionHash, Guid OriginalCrewId, Guid StartEffectId, Guid StartOriginId, string StartHash,
    Guid FinishEffectId, Guid FinishOriginId, string FinishHash, Guid StartAdmissionId, Guid FinishAdmissionId,
    Guid StartImporterId, Guid FinishImporterId, bool OriginalTimeVerified, NormalOfflineReviewedEvidenceFact[] Evidence)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static NormalOfflineReviewDecisionFact? Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("normalOfflineAcceptance", out var value)
            ? value.Deserialize<NormalOfflineReviewDecisionFact>(Json) : null;
    }
}
public sealed record NormalOfflineReviewedEvidenceFact(Guid EvidenceLinkId, Guid CaptureOriginId, Guid FileId,
    string? FileVersion, string Checksum, string Purpose, DateTimeOffset? ClaimedCapturedAt);

public sealed record NormalOfflineReviewAvailabilityFact(bool Eligible, string[] MissingReasons,
    NormalOfflineReviewDecisionFact? CurrentDecision = null);
