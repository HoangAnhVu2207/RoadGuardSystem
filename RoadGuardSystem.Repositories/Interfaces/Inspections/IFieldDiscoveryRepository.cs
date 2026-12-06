using System.Text.Json;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.Repositories.Repairs;

namespace RoadGuardSystem.Repositories.Inspections;

public sealed record FieldDiscoveryGrantInput(Guid AssignmentId, Guid PolicyRevisionId, Guid SegmentId,
    RepairActualScopeData Scope, string RepairPlan, DateTimeOffset StartsAt, DateTimeOffset EndsAt);
public sealed record FieldDiscoveryDraftInput(Guid ClientObservationId);
public sealed record FieldDiscoveryRevokeInput(string Reason);
public sealed record FieldDiscoverySubmitInput(Guid OriginId, Guid? GrantId, string Description, string DefectTypeCode,
    DefectSeverity Severity, DateTimeOffset ObservedAt, RepairFieldPositionData? LocationProof, RepairActualScopeData? Scope,
    RepairFieldMeasurementData[]? Measurements, Dictionary<string, bool?>? StopConditions, FieldDiscoveryPhotoInput[]? Evidence, string? ChecklistVersion = null);
public sealed record FieldDiscoveryPhotoInput(Guid FileId, string ChecksumSha256, double? Longitude, double? Latitude, DateTimeOffset? CapturedAt);
public sealed record FieldDiscoveryDecisionInput(Guid OriginId, string Decision, string Reason, Guid? DefectId);

public sealed record FieldDiscoveryGrantView(Guid Id, Guid ParentAssignmentId, Guid CrewId, Guid PolicyRevisionId,
    string DefectTypeCode, Guid SegmentId, RepairActualScopeData Scope, string RepairPlan, DateTimeOffset StartsAt,
    DateTimeOffset EndsAt, DateTimeOffset? RevokedAt, string Version, string ChecklistVersion,
    RepairMeasurementRule[] Measurements, string[] StopConditions);
public sealed record FieldDiscoveryEntryView(Guid Id, string Kind, Guid ActorId, DateTimeOffset RecordedAt,
    JsonElement Payload, string[] ReasonCodes);
public sealed record FieldDiscoveryRepairView(Guid PackageId, Guid ItemId, Guid TaskId, Guid AssignmentId, string Version);
public sealed record FieldDiscoveryView(Guid Id, Guid ProjectId, Guid ParentTaskId, Guid ParentAssignmentId, Guid CrewId,
    string State, Guid? DefectId, DateTimeOffset CreatedAt, string Version, string[] ReasonCodes,
    FieldDiscoveryRepairView? Repair, FieldDiscoveryEntryView[] History);
public sealed record FieldDiscoveryListItem(Guid Id, Guid ParentTaskId, Guid CrewId, string State,
    Guid? DefectId, DateTimeOffset CreatedAt, string Version);
public sealed record FieldDiscoveryPage(FieldDiscoveryListItem[] Items, Guid? NextAfterId);

public interface IFieldDiscoveryRepository
{
    Task<bool> CanAccessPhotoAsync(Guid actor, UserRoleCode role, Guid project, Guid observation, bool mutation, CancellationToken token);
    Task<bool> IsSubmittedPhotoAsync(Guid project, Guid observation, Guid file, CancellationToken token);
    Task<RepairWorkflowResult> CreateDraftAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        FieldDiscoveryDraftInput input, string key, CancellationToken token);
    Task<RepairWorkflowResult> CreateGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask,
        FieldDiscoveryGrantInput input, string key, CancellationToken token);
    Task<RepairWorkflowResult> RevokeGrantAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask, Guid grant,
        FieldDiscoveryRevokeInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> ListGrantsAsync(Guid actor, UserRoleCode role, Guid project, Guid parentTask, CancellationToken token);
    Task<RepairWorkflowResult> SubmitAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoverySubmitInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> DecideAsync(Guid actor, UserRoleCode role, Guid project, Guid observation,
        FieldDiscoveryDecisionInput input, string key, string version, CancellationToken token);
    Task<RepairWorkflowResult> ReadDiscoveryAsync(Guid actor, UserRoleCode role, Guid project, Guid? observation,
        Guid? afterId, int limit, string? state, CancellationToken token);
}
