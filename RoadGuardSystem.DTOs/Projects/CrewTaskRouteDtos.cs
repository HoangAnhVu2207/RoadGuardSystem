using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Projects;

public sealed record CrewTaskRouteResponseDto(Guid RouteId, string GeometryVersion, double[][] Centerline,
    CrewTaskRouteSectionDto[] Sections, DateTimeOffset WarrantyEndsAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] CrewTaskRouteStripDto[]? RequiredStrips = null);

public sealed record CrewTaskRouteStripDto(Guid SectionId, string StripId, decimal FromM, decimal ToM);

public sealed record CrewTaskRouteSectionDto(Guid SectionId, double FromM, double ToM, double WidthM,
    DateTimeOffset WarrantyEndsAt);

public sealed record ProjectEligibleAssigneesResponseDto(ProjectEligibleAssigneeDto[] Items,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] string? NextCursor);

public sealed record ProjectEligibleAssigneeDto(Guid UserId, string DisplayName);
