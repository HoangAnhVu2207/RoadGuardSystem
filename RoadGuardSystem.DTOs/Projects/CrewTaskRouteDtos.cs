using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Projects;

public sealed record ProjectRouteListDto(ProjectRouteItemDto[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);

public sealed record ProjectRouteItemDto(Guid RouteId, string GeometryVersion,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RouteCode = null);

public sealed record CrewTaskRouteResponseDto(Guid RouteId, string GeometryVersion, double[][] Centerline,
    CrewTaskRouteSectionDto[] Sections, DateTimeOffset WarrantyEndsAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CrewTaskRouteStripDto[]? RequiredStrips = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] bool? SourceCurrent = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? RouteCode = null);

public sealed record CrewTaskRouteStripDto(Guid SectionId, string StripId, decimal FromM, decimal ToM);

public sealed record CrewTaskRouteSectionDto(Guid SectionId, double FromM, double ToM, double WidthM,
    DateTimeOffset WarrantyEndsAt, Guid RoadSectionVersionId);

public sealed record ProjectEligibleAssigneesResponseDto(ProjectEligibleAssigneeDto[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);

public sealed record ProjectEligibleAssigneeDto(Guid UserId, string DisplayName);

public sealed record ProjectRouteSetupRequestDto(ProjectRouteSelectionDto?[]? Sections);

public sealed record ProjectRouteSelectionDto(Guid RoadSectionId, Guid RoadSectionVersionId, Guid SegmentSetId,
    bool? ReverseSection);

public sealed record ProjectRouteCandidatePageDto(ProjectRouteCandidateDto[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] Guid? NextCursor);

public sealed record ProjectRouteCandidateDto(Guid RoadSectionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? RoadSectionVersionId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] Guid? SegmentSetId,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double[]? Start,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double[]? End,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? LengthM,
    ProjectRouteWidthDto[] WidthProfile,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? WarrantyEndsAt,
    string[] Warnings, Guid[] RouteIds);

public sealed record ProjectRouteWidthDto(decimal FromM, decimal ToM, decimal WidthM);
