using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record FieldRepairPointCreateDto(Guid ClientObservationId, Guid AssignmentId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] int? FlowVersion = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubjectKind = null);
public sealed record FieldRepairPointViewDto(Guid Id, Guid ProjectId, Guid ParentTaskId, Guid AssignmentId,
    Guid CrewId, int FlowVersion, string State, string SourceState, Guid? DefectId, string Version,
    DateTimeOffset CreatedAt, Guid? LatestAssessmentId, Guid? LatestSubmissionId,
    DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, DateTimeOffset? WindowExpiresAt,
    DateTimeOffset? ConfirmedAt, string SourceVersion, string ExecutionTimeBasis = "NOT_STARTED",
    DateTimeOffset? ClaimedStartedAt = null, DateTimeOffset? ClaimedFinishedAt = null);
public sealed record FieldRepairPointListItemDto(Guid Id, Guid ParentTaskId, Guid CrewId, string State,
    string SourceState, DateTimeOffset CreatedAt, string Version);
public sealed record FieldRepairPointPageDto(FieldRepairPointListItemDto[] Items, string? NextCursor, int Limit);
