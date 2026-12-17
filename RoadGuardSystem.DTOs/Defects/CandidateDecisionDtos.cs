using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Defects;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CandidateClassificationDto(string? DefectTypeCode, string? CauseCategoryCode, string? Severity,
    Guid RoadSectionVersionId, Guid? SegmentId = null);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CandidateDecisionRequestDto(string? SourceKind, Guid SourceId, string? SourceVersion,
    string? GeometryVersion, string? Decision, Guid? TargetDefectId, string? TargetVersion,
    CandidateClassificationDto? Classification, string? Reason, Guid? SupersedesDecisionId = null, string? PreviousDecisionVersion = null,
    CandidateRecurrenceDto? Recurrence = null);
public sealed record CandidateRecurrenceDto(Guid PreviousDefectId, Guid PriorRepairDecisionId, Guid[] EvidenceFileIds, string? ExpectedLifecycleVersion = null);
public sealed record CandidateDecisionResponseDto(Guid Id, string SourceKind, Guid SourceId, string Decision,
    Guid? DefectId, string Version, Guid? SupersedesDecisionId)
{
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects.CandidateDecisionResponseFact?(CandidateDecisionResponseDto? value)
        => value is null ? null! : new(value.Id, value.SourceKind, value.SourceId, value.Decision, value.DefectId, value.Version, value.SupersedesDecisionId);
    [return: System.Diagnostics.CodeAnalysis.NotNullIfNotNull(nameof(value))]
    public static implicit operator CandidateDecisionResponseDto?(global::RoadGuardSystem.BusinessObjects.PersistenceFacts.Defects.CandidateDecisionResponseFact? value)
        => value is null ? null! : new(value.Id, value.SourceKind, value.SourceId, value.Decision, value.DefectId, value.Version, value.SupersedesDecisionId);
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiDecisionClassificationDto(string? DefectTypeCode, string? Severity);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record AiDecisionRequestDto(string? Decision, [property: JsonRequired] Guid? TargetDefectId,
    string? Reason, AiDecisionClassificationDto? Classification = null);

public sealed record AiCandidatePointDto(decimal Latitude, decimal Longitude, decimal AccuracyMeters);
public sealed record AiCandidateItemDto(Guid CandidateId, string Code, Guid FrameFileId, AiCandidatePointDto? Point,
    string Version, Guid SourceId)
{
    public AiCandidateTraceDto? Trace { get; init; }
}
public sealed record AiCandidateBoundingBoxDto(decimal X, decimal Y, decimal Width, decimal Height);
public sealed record AiCandidateTraceDto(string SourceStatus, Guid FrameFileId, string FrameFileVersion,
    Guid RouteVersionId, string GeometryVersion, string CoordinateSystem, long? TimestampMs,
    AiCandidateBoundingBoxDto? BoundingBox, int? FrameWidth, int? FrameHeight, Guid? SourceVideoFileId,
    string? SourceVideoFileVersion, Guid? ClipId, Guid? LegId, int? ClipGeneration, string? MissionGeometryVersion);
public sealed record AiCandidateOperationsQuery(Guid? MissionId, string? Search, string? SourceStatus, string? Decision,
    int Limit, string? Cursor);
public sealed record AiCandidateOperationsItemDto(Guid CandidateId, Guid MissionId, Guid SourceId, string? Code,
    string SourceStatus, string Decision, bool CanDecide, string? Version, AiCandidatePointDto? Point,
    AiCandidateTraceDto? Trace);
public sealed record AiCandidateOperationsPageDto(IReadOnlyList<AiCandidateOperationsItemDto> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);
public sealed record AiCandidatePageDto(IReadOnlyList<AiCandidateItemDto> Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);
public sealed record AiDecisionResponseDto(Guid CandidateId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? DefectId, Guid SourceId, string Version,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? Severity);
