using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Reports;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record RequestReporterSupplementDto(Guid ReportId, string? ReasonCode, string? Message);
