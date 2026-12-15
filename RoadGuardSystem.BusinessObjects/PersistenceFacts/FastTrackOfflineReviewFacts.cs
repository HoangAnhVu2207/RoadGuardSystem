using System.Text.Json;
using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.BusinessObjects.PersistenceFacts.Repairs;

public sealed record FastTrackOfflineReviewDecisionFact(Guid ReviewId, string Basis, Guid ActorId,
    Guid ResponsibilityProjectId, DateTimeOffset ReviewedAt, string Reason, FastTrackOfflineAcceptance Confirmations,
    Guid ItemId, Guid BindingId, Guid TaskId, Guid AssignmentId, Guid AttemptId, Guid IntakeLinkId,
    Guid SubmissionId, string SubmissionHash, Guid OriginalCrewId, Guid StartEffectId, Guid FinishEffectId,
    string StartHash, string FinishHash, Guid? StartAdmissionId, Guid? FinishAdmissionId,
    Guid AuthorizationId, Guid EligibilityId, Guid CoverageMappingId, Guid PolicyRevisionId,
    DateTimeOffset OriginalWindowStart, DateTimeOffset OriginalWindowEnd,
    DateTimeOffset StartServerReceivedAt, DateTimeOffset FinishServerReceivedAt,
    bool OriginalTimeVerified, string ExecutionTimeCompliance, NormalOfflineReviewedEvidenceFact[] Evidence,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackTimeReconciliation? TimeReconciliation = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] FastTrackOfflineAuthorityReviewFact? OfflineAuthority = null)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public static FastTrackOfflineReviewDecisionFact? Read(string json)
    {
        using var doc = JsonDocument.Parse(json);
        return doc.RootElement.TryGetProperty("fastTrackOfflineAcceptance", out var value)
            ? value.Deserialize<FastTrackOfflineReviewDecisionFact>(Json) : null;
    }
}

public sealed record FastTrackOfflineReviewAvailabilityFact(bool Eligible, string[] MissingReasons,
    FastTrackOfflineReviewDecisionFact? CurrentDecision = null);

public sealed record FastTrackOfflineAuthorityReviewFact(Guid AuthorityId, DateTimeOffset IssuedAt,
    DateTimeOffset ExecutionExpiresAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? SyncDueAt,
    DateTimeOffset BatchReceivedAt, DateTimeOffset EvidenceDueAt,
    NormalOfflineReviewedEvidenceFact[] BeforeEvidence, NormalOfflineReviewedEvidenceFact[] AfterEvidence,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? TaskDueAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SyncLate = null);
