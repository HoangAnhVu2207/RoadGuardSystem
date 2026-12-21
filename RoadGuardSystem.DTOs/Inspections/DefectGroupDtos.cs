using System.Text.Json.Serialization;
namespace RoadGuardSystem.DTOs.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DefectGroupCreateInput(string DisplayName, IReadOnlyList<DefectGroupMemberInput> Defects);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DefectGroupMemberInput(Guid DefectId, string DefectVersion);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DefectGroupMembersInput(IReadOnlyList<DefectGroupMemberInput> Defects);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record DefectGroupReasonInput(string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MeasurementBatchInput(Guid AssignedToUserId, DateTimeOffset DueAt,
    string? Instructions, IReadOnlyList<MeasurementBatchPointInput> Items, Guid? ParentBatchId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] string? MeasurementExecutionMode = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)] Guid? PolicySetRevisionId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record MeasurementBatchPointInput(Guid DefectId, string DefectVersion, Guid? SurveyId,
    string SourceKind, Guid RouteVersionId, Guid? SegmentSetId, Guid? LayoutRevisionId, string? SlabId,
    string Purpose, byte RequiredMeasurementType, string MeasurementScope, string? Instructions,
    Guid? MapPublicationId = null, Guid? CrsProfileRevisionId = null, Guid? FieldDiscoveryId = null)
{
    public FieldTaskCreateInput ToField(MeasurementBatchInput batch) => new(DefectId, DefectVersion, SurveyId,
        SourceKind, RouteVersionId, SegmentSetId, LayoutRevisionId, SlabId, Purpose, RequiredMeasurementType,
        MeasurementScope, Instructions ?? batch.Instructions, batch.AssignedToUserId, batch.DueAt,
        MapPublicationId, CrsProfileRevisionId, FieldDiscoveryId);
}
public sealed record DefectGroupListInput(Guid? AfterId, int Limit, Guid? GroupId = null);
public sealed record DefectGroupResult(int Status, string? Code = null, object? Value = null,
    string? Version = null, bool Replayed = false);

// Read contracts describe the runtime representation. Existing FIELD states remain authoritative.
public sealed record DefectGroupViewDto(Guid Id, Guid ProjectId, string DisplayName, string Status,
    DateTimeOffset CreatedAt, DateTimeOffset? ClosedAt, string Version,
    IReadOnlyList<DefectGroupMemberViewDto> Members, IReadOnlyList<Guid> BatchIds, System.Text.Json.JsonElement WorkflowLinks);
public sealed record DefectGroupMemberViewDto(Guid Id, Guid DefectId, string DefectVersionAtAdd,
    DateTimeOffset AddedAt, DateTimeOffset? RemovedAt, string? RemovalReason,
    System.Text.Json.JsonElement DefectStatus, string CurrentDefectVersion);
public sealed record MeasurementBatchViewDto(Guid Id, Guid ProjectId, Guid GroupId, Guid? ParentBatchId,
    Guid AssignedCrewId, DateTimeOffset DueAt, string? Instructions, DateTimeOffset CreatedAt,
    string Version, string ProgressScope, MeasurementBatchProgressDto Progress, IReadOnlyList<MeasurementBatchTaskDto> Items);
public sealed record MeasurementBatchProgressDto(int AssignedCount, int SubmittedCount, int PmReviewedCount,
    int PmConfirmedCount, int ReworkCount, int CompletedCount, int CancelledCount);
public sealed record MeasurementBatchTaskDto(Guid Id, Guid DefectId, Guid FieldTaskId, string DefectVersionAtDispatch,
    string Status, byte RequiredMeasurementType, string MeasurementScope, string? Instructions, string Version,
    string Purpose, string SourceKind, Guid? FieldDiscoveryId, Guid? AssignedToUserId, string FieldTaskPath, string DefectPath,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? MeasurementExecutionMode = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? PolicySetRevisionId = null);
public sealed record DefectGroupPageDto(IReadOnlyList<DefectGroupViewDto> Items, Guid? NextCursor);
public sealed record MeasurementBatchPageDto(IReadOnlyList<MeasurementBatchViewDto> Items, Guid? NextCursor);
public sealed record DefectGroupHistoryDto(Guid Id, Guid GroupId, Guid? BatchId, Guid ActorId, string Action,
    DateTimeOffset OccurredAt, System.Text.Json.JsonElement Facts);
public sealed record DefectGroupHistoryPageDto(IReadOnlyList<DefectGroupHistoryDto> Items, Guid? NextCursor);
public sealed record MeasurementPreviewDto(Guid GroupId, string GroupVersion, IReadOnlyList<MeasurementPreviewPointDto> Items);
public sealed record MeasurementPreviewPointDto(Guid DefectId, bool Eligible, int Status, string? ReasonCode);
