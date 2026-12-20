using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.Repositories.Repairs;
using System.Text.Json;

namespace RoadGuardSystem.Repositories.Inspections;

public sealed record FieldRepairPointCreateInput(Guid ClientObservationId, Guid AssignmentId);
public sealed record FieldRepairPointView(Guid Id, Guid ProjectId, Guid ParentTaskId, Guid AssignmentId,
    Guid CrewId, int FlowVersion, string State, string SourceState, Guid? DefectId, string Version,
    DateTimeOffset CreatedAt, Guid? LatestAssessmentId, Guid? LatestSubmissionId,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? WindowExpiresAt,
    DateTimeOffset? ConfirmedAt, string SourceVersion, string ExecutionTimeBasis = "NOT_STARTED",
    DateTimeOffset? ClaimedStartedAt = null, DateTimeOffset? ClaimedFinishedAt = null);
public sealed record FieldRepairPointListItem(Guid Id, Guid ParentTaskId, Guid CrewId, string State,
    string SourceState, DateTimeOffset CreatedAt, string Version);
public sealed record FieldRepairPointPage(FieldRepairPointListItem[] Items, Guid? NextAfterId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointPhotoInput(Guid FileId, Guid CaptureOriginId, string Purpose, string ChecksumSha256,
    string FileVersion, DateTimeOffset? CapturedAt = null, JsonElement? CaptureFacts = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointAssessmentInput(Guid OriginId, FieldDiscoverySubmitInput Source, FieldPointPhotoInput[] Photos);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointExecutionInput(Guid OriginId, Guid DependencyId);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointResultInput(Guid OriginId, Guid AssessmentId, Guid StartOriginId, Guid FinishOriginId, FieldPointPhotoInput[] Photos);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointReviewInput(Guid OriginId, Guid SubmissionId, string Decision, string Reason,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RoadGuardSystem.BusinessObjects.Repairs.FastTrackOfflineAcceptance? OfflineAcceptance = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointFinalInput(Guid OriginId, Guid ReviewId, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointIncidentInput(Guid OriginId, Guid StartOriginId, string Reason, FieldPointPhotoInput[] Photos);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointStopInput(Guid OriginId, Guid StartOriginId, string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointDispositionInput(Guid OriginId, Guid IncidentId, string Disposition, string Reason, string SourceVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldPointSourceCorrectionInput(Guid OriginId, Guid SupersedesDecisionId, string Action,
    string Reason, string SourceVersion, Guid? DefectId = null, string? DefectVersion = null);
public sealed record FieldPointCommand(string Action, Guid OriginId, object Input);
public sealed record FieldPointActionView(Guid EntryId, FieldRepairPointView Point, string[] ReasonCodes);
public sealed record FieldPointGrantView(int FlowVersion, string ExecutionMode, FieldDiscoveryGrantView Grant);
public sealed record FieldPointHistoryEntry(Guid Id, Guid OriginId, Guid ActorId, string Kind,
    DateTimeOffset ServerRecordedAt, string ContentHash, JsonElement Payload, FieldPointPhotoInput[] Photos, string[] ReasonCodes, string ResultVersion);
public sealed record FieldPointHistoryView(FieldRepairPointView Point, Guid? ParentStartOriginId,
    DateTimeOffset? OriginalWindowStartedAt, string ExecutionTimeBasis, FieldPointHistoryEntry[] Entries, Guid? NextAfterEntryId);

public interface IFieldRepairPointRepository
{
    Task<RepairWorkflowResult> CorrectPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointSourceCorrectionInput input, string key, string pointVersion, CancellationToken token);
    Task<RepairWorkflowResult> ReadPointHistoryAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        Guid? afterEntryId, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token);
    Task<RepairWorkflowResult> ListPointGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid task, CancellationToken token);
    Task<RepairWorkflowResult> CreatePointGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldDiscoveryGrantInput input, string key, string parentVersion, CancellationToken token);
    Task<RepairWorkflowResult> ExecutePointAsync(Guid actor, UserRoleCode role, Guid project, Guid pointId,
        FieldPointCommand command, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> SubmitPointSourceAsync(Guid actor, UserRoleCode role, Guid project, Guid point,
        FieldDiscoverySubmitInput input, string key, string sourceVersion, CancellationToken token);
    Task<RepairWorkflowResult> RecordPointAsync(Guid actor, UserRoleCode role, Guid project, Guid task,
        FieldRepairPointCreateInput input, string key, string parentVersion, CancellationToken token);
    Task<RepairWorkflowResult> ReadPointAsync(Guid actor, UserRoleCode role, Guid project, Guid? point,
        Guid? parentTaskId, string? state, int limit, Guid? afterId, Func<CancellationToken, Task<bool>> projectGuard, CancellationToken token);
}
