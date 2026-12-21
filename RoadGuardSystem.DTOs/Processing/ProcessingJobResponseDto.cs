namespace RoadGuardSystem.DTOs.Processing;

public sealed record ProcessingJobResponseDto(
    Guid Id,
    string Status,
    Guid? ResultId,
    int AttemptNumber,
    string Version,
    string JobType,
    string? Error,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? GpsRecheckDatasetId = null,
    [property: System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? GpsRecheckVideoFileId = null);
