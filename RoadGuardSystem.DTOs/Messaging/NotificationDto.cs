namespace RoadGuardSystem.DTOs.Messaging;

public sealed record NotificationDto(
    Guid Id,
    string Message,
    Guid? ResourceId,
    bool Read,
    DateTimeOffset OccurredAt,
    string Version)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotificationMetadataDto? Metadata { get; init; }
    public string? Priority { get; init; }
    public string? PriorityPolicy { get; init; }
    public string? PriorityReasonCode { get; init; }
    public DateTimeOffset? PriorityEvaluatedAt { get; init; }
}

public sealed record NotificationMetadataDto(string? EventCode, string? SenderKind, Guid? ProjectId, Guid? TaskId, Guid? TaskProjectId, string? TaskCode, Guid? DatasetId, Guid? AssessmentId);
