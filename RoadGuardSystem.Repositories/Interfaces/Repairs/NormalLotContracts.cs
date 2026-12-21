using System.Text.Json;
using System.Text.Json.Serialization;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.Repositories.Repairs;

public sealed record NormalLotOption(string RoadPart, string RoadPartLabel, string MethodCode, string MethodLabel,
    string DefectTypeCode, string ChecklistVersion, string Version, DateTimeOffset EffectiveFrom, DateTimeOffset EffectiveTo);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LotPlan(string? RoadPart = null, string? MethodCode = null, string? RepairPlan = null,
    string? ChecklistVersion = null, bool? IsUrgent = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LotMemberInput(Guid MeasurementBatchItemId, Guid FieldTaskId, Guid DefectId,
    RepairActualScopeData? Scope = null, LotPlan? Overrides = null, Guid? SourceId = null, string? SourceHash = null,
    Guid? ItemId = null, string? ItemVersion = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LotProposal(Guid MeasurementBatchId, string MeasurementBatchVersion, string Name,
    LotPlan Defaults, LotMemberInput[] Members, string? PreviewHash = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LotDecision(string Reason, Guid[]? AffectedMemberIds = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record LotDispatch(Guid CrewId, DateTimeOffset DueAt, string Instructions);
public sealed record LotRead(Guid? MeasurementBatchId, string? State, Guid? AfterId, int Limit, int? Revision = null);
public sealed record LotCommand(Guid Actor, UserRoleCode Role, Guid Project, string Action, Guid? LotId,
    object Input, string Key, string Version);
public sealed record LotSource(string Kind, Guid Id, string ContentHash, string? Version, decimal? ChainageMeters, JsonElement Evidence);
public sealed record LotProblem(Guid? MemberId, string Code);
public sealed record LotPin(Guid BatchItemId, Guid DefectId, Guid TaskId, string TaskVersion, string DefectVersion,
    Guid? PackageId, Guid? ItemId, string? ItemVersion, Guid? ContextId, LotSource Source,
    RepairActualScopeData Scope, LotPlan Plan, NormalLotOption Option);
public sealed record LotPreview(string PreviewHash, LotPin[] Members, LotProblem[] BlockingReasons,
    Guid[][] SuggestedPartitions, object[] Diagnostics);
public sealed record LotSnapshot(LotProposal Proposal, LotPin[] Members);
public sealed record LotDetail(Guid LotId, int Revision, Guid MeasurementBatchId, string Name, string State,
    Guid SubmittedBy, DateTimeOffset SubmittedAt, Guid? ReviewedBy, DateTimeOffset? ReviewedAt,
    JsonElement? Decision, Guid? NormalDispatchGroupId, Guid? IntentId, int MemberCount, int ApprovedCount,
    int AssignedCount, int SubmittedCount, int ConfirmedCount, string[] AllowedActions, LotProblem[] BlockingReasons,
    LotPin[] Members, NormalGroupMemberFact[] Tasks, Guid[] SupplementRequiredItemIds, string Version);
public sealed record LotPage(LotDetail[] Items, Guid? NextAfterId, int Limit);
