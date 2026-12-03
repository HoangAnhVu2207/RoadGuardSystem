using System.ComponentModel.DataAnnotations;
using System.Text.Json.Serialization;

namespace RoadGuardSystem.DTOs.Devices;

public sealed record DroneRegistryDto(Guid Id, string SerialNo, string? Model, string Status, string? ChecklistVersion, string Version);
public sealed record DroneRegistryPageDto(IReadOnlyList<DroneRegistryDto> Items, string? NextCursor);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CreateDroneDto([Required] string SerialNo, string? Model, [Required] string Status, string? ChecklistVersion, [Required] string Reason);
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record UpdateDroneDto
{
    private string? _model;
    private string? _status;
    private string? _checklistVersion;
    [JsonConstructor] public UpdateDroneDto() { }
    public UpdateDroneDto(string? model, string? status, string? checklistVersion, string reason)
    { Model = model; Status = status; ChecklistVersion = checklistVersion; Reason = reason; }
    public string? Model { get => _model; init { _model = value; ModelSpecified = true; } }
    public string? Status { get => _status; init { _status = value; StatusSpecified = true; } }
    public string? ChecklistVersion { get => _checklistVersion; init { _checklistVersion = value; ChecklistVersionSpecified = true; } }
    [Required] public string Reason { get; init; } = string.Empty;
    [JsonIgnore] public bool ModelSpecified { get; private set; }
    [JsonIgnore] public bool StatusSpecified { get; private set; }
    [JsonIgnore] public bool ChecklistVersionSpecified { get; private set; }
}
