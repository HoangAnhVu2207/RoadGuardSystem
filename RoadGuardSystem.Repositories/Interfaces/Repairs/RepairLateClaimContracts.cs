using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairLateClaimCreateInput(Guid StartOriginId, string Explanation);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairLateClaimEvidenceInput(Guid FileId, string ChecksumSha256, DateTimeOffset CapturedAt);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairLateClaimSubmitInput(Guid? FinishOriginId, bool ClaimedCompleted, string Explanation, RepairLateClaimEvidenceInput[] Evidence);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RepairLateClaimDecisionInput(string Decision, string Reason, bool EvidenceReviewed = false,
    bool OriginalTimeUnverifiedAcknowledged = false, bool NoRetroactiveAuthorityAcknowledged = false);

public sealed record RepairLateClaimSourceView(Guid StartBindingId, Guid StartBatchId, Guid StartAdmissionId,
    Guid StartOriginId, Guid StartEffectId, string StartContentHash, Guid DeviceRegistrationId, Guid AuthorizationId,
    Guid AssessmentId, DateTimeOffset OriginalWindowStart, DateTimeOffset OriginalWindowEnd,
    DateTimeOffset ClaimedStartAt, DateTimeOffset StartReceivedAt,
    Guid? FinishOriginId = null, Guid? FinishEffectId = null, string? FinishContentHash = null,
    Guid? FinishBatchId = null, Guid? FinishAdmissionId = null, DateTimeOffset? ClaimedFinishAt = null);
public sealed record RepairLateClaimEvidenceView(Guid FileId, string ChecksumSha256, string FileVersion, DateTimeOffset ClaimedCapturedAt);
public sealed record RepairLateClaimEntryView(Guid Id, Guid? PreviousEntryId, string Kind, Guid ActorId, string Reason,
    DateTimeOffset RecordedAt, string ContentHash, RepairLateClaimSourceView Source, RepairLateClaimEvidenceView[] Evidence,
    string[] MissingReasons, bool OriginalTimeVerified = false, bool ExecutionAuthorizationCreated = false, bool FormalRepairResolved = false);
public sealed record RepairLateClaimView(Guid Id, Guid ProjectId, Guid PackageId, Guid ItemId, Guid TaskId, Guid CrewId,
    Guid StartOriginId, string State, int Revision, Guid? LatestSubmissionId, string Version,
    RepairLateClaimEntryView[] History, bool OriginalTimeVerified = false, bool ExecutionAuthorizationCreated = false, bool FormalRepairResolved = false);
public sealed record RepairLateClaimListItem(Guid Id, Guid TaskId, Guid CrewId, string State, int Revision, DateTimeOffset CreatedAt, string Version);
public sealed record RepairLateClaimPage(RepairLateClaimListItem[] Items, Guid? NextAfterId);
public sealed record RepairLateClaimScope(Guid ActorId, UserRoleCode Role, Guid ProjectId, Guid PackageId, Guid ItemId, Guid TaskId);

public interface IRepairLateClaimRepository
{
    Task<RepairWorkflowResult> CreateAsync(RepairLateClaimScope scope, RepairLateClaimCreateInput input, string key, CancellationToken token);
    Task<RepairWorkflowResult> SubmitAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimSubmitInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> DecideAsync(RepairLateClaimScope scope, Guid claim, RepairLateClaimDecisionInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> ReadAsync(RepairLateClaimScope scope, Guid? claim, Guid? afterId, int limit, string? state, CancellationToken token);
}
