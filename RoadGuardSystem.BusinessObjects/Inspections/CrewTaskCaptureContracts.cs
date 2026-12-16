using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Inspections;

[System.Text.Json.Serialization.JsonUnmappedMemberHandling(System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskCaptureDeclaration(Guid RevisionId, Guid TimeAnchorId, int Round, Guid ClientResultId,
    Guid CaptureOriginId, string Purpose, DateTimeOffset CapturedAt, double? Latitude, double? Longitude,
    double? AccuracyMeters, string MediaType, long SizeBytes, string ChecksumSha256)
{
    public const string CurrentConditionPurpose = "CURRENT_CONDITION";
}

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskCaptureAdmissionInput(
    [property: JsonRequired] Guid AssignmentId,
    [property: JsonRequired] Guid DeviceId,
    [property: JsonRequired] Guid SnapshotId,
    [property: JsonRequired] Guid RevisionId,
    [property: JsonRequired] Guid TimeAnchorId,
    [property: JsonRequired] Guid OriginId,
    [property: JsonRequired] Guid CaptureOriginId,
    [property: JsonRequired] Guid ClientResultId,
    [property: JsonRequired] string Purpose,
    [property: JsonRequired] DateTimeOffset CapturedAt,
    [property: JsonRequired] string ChecksumSha256);

public sealed record CrewTaskCaptureAdmissionResponse(Guid AdmissionId, Guid CaptureOriginId, Guid UploadTargetId);
