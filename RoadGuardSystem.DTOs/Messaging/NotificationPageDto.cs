namespace RoadGuardSystem.DTOs.Messaging;

public sealed record NotificationPageDto(
    IReadOnlyList<NotificationDto> Items,
    string? NextCursor,
    DateTimeOffset AsOf,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    int? UnreadCount = null);
