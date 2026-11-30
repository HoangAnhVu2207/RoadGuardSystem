namespace RoadGuardSystem.Repositories.Messaging;

public sealed record NotificationReadView(
    Guid Id,
    string Message,
    Guid ResourceId,
    bool Read,
    DateTimeOffset OccurredAtUtc,
    byte[] RowVersion)
{
    public NotificationPriorityFact? Priority { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public NotificationMetadataFact? Metadata { get; init; }
}

public sealed record NotificationPriorityFact(string Value, string ReasonCode, DateTimeOffset EvaluatedAt)
{
    public const string Policy = "MANDATORY_DEADLINE_V1";
}

public sealed record NotificationMetadataFact(string? EventCode = null, string? SenderKind = null, Guid? ProjectId = null, Guid? TaskId = null, Guid? TaskProjectId = null, string? TaskCode = null, Guid? DatasetId = null, Guid? AssessmentId = null);
