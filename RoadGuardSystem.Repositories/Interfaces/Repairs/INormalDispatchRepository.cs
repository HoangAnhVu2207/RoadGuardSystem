using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;

namespace RoadGuardSystem.Repositories.Repairs;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record PointMeasuredSource(string Kind, Guid Id, string Version, string ContentHash);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupingContextInput(Guid? ExpectedLatestContextId, Guid SourceSubmissionId, string SourceHash,
    string RoadPart, string MethodCode, bool IsUrgent, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] PointMeasuredSource? MeasuredSource = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupSelection(Guid ItemId, Guid ContextId, string ItemVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupCreateInput(string Name, NormalGroupSelection[] Members);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupCloseInput(bool Completed, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupDispatchMemberInput(Guid ItemId, string ItemVersion, RepairItemAssignData Assignment);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record NormalGroupDispatchInput(Guid CrewId, NormalGroupDispatchMemberInput[] Members);
public sealed record NormalGroupCandidateFact(Guid PackageId, Guid ItemId, string ItemVersion, NormalGroupingContext? Context,
    RepairGroupingCandidate Grouping);
public sealed record NormalGroupCandidatesFact(NormalGroupCandidateFact[] Items, RepairGroupingResult Suggestions);
public sealed record NormalGroupMemberFact(Guid ItemId, Guid PackageId, Guid DefectId, Guid ContextId, string State,
    Guid? CrewId, Guid? TaskId, Guid? AssignmentId, string ItemVersion, bool Confirmed);
public sealed record NormalGroupFact(Guid Id, Guid ProjectId, string Name, string State, string Visibility,
    NormalGroupMemberFact[] Members, int ConfirmedCount, string Version, string RecordedState);
public sealed record NormalGroupPageFact(NormalGroupFact[] Items, Guid? NextAfterGroupId, int Limit);
public sealed record NormalGroupDispatchReceipt(Guid IntentId, Guid GroupId, string State);
public sealed record NormalGroupDispatchStepFact(Guid ItemId, string State, string? Code, DateTimeOffset? ObservedAt,
    Guid BindingId, Guid TaskId, Guid AssignmentId, string SourceVersion);
public sealed record NormalGroupDispatchProgress(Guid IntentId, Guid GroupId, string State, NormalGroupDispatchStepFact[] Steps);

public interface INormalDispatchRepository
{
    Task<RepairWorkflowResult> LotAsync(LotCommand command, CancellationToken token);
    Task<RepairWorkflowResult> ListAsync(Guid actor, UserRoleCode role, Guid project, Guid? afterGroupId, int limit, CancellationToken token);
    Task<RepairWorkflowResult> CandidatesAsync(Guid actor, UserRoleCode role, Guid project, CancellationToken token);
    Task<RepairWorkflowResult> ContextAsync(Guid actor, UserRoleCode role, Guid project, Guid packageId, Guid itemId,
        NormalGroupingContextInput input, string key, string itemVersion, CancellationToken token);
    Task<RepairWorkflowResult> CreateAsync(Guid actor, UserRoleCode role, Guid project, NormalGroupCreateInput input, string key, CancellationToken token);
    Task<RepairWorkflowResult> ReadAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, CancellationToken token);
    Task<RepairWorkflowResult> CloseAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, NormalGroupCloseInput input,
        string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> DispatchAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, NormalGroupDispatchInput input,
        string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> DispatchProgressAsync(Guid actor, UserRoleCode role, Guid project, Guid groupId, Guid intent, CancellationToken token);
}
