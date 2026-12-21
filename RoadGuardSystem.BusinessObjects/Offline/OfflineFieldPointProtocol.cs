using System.Text.Json;
using System.Security.Cryptography;
using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Offline;

// V3 point payload. Omitted from legacy envelopes; it does not repurpose a native RepairItem reference.
[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfflineFieldPointPayload(Guid PointId, string Action, JsonElement Body,
    OfflineFieldPointCapture[] Captures,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? OccurredAt = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfflineFieldPointCapture(Guid CaptureOriginId, string Purpose, string ChecksumSha256,
    string MediaType, long SizeBytes, DateTimeOffset? CapturedAt,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Facts = null);

public static class OfflineFieldPointProtocol
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    public const int Version = 3;
    public const string SnapshotProperty = "fieldPointAuthority";
    public static string Kind(string action) => action switch
    {
        "record" => "POINT_RECORD",
        "source" => "POINT_SOURCE",
        "assess" => "POINT_ASSESSMENT",
        "start" => "POINT_START",
        "finish" => "POINT_FINISH",
        "submit" => "POINT_SUBMISSION",
        "incident" => "POINT_INCIDENT",
        _ => throw new ArgumentException("A finite point action is required.", nameof(action))
    };

    public static string CoreHash(Guid task, Guid assignment, Guid actor, OfflineFieldPointPayload point)
        => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(new
        { taskId = task, assignmentId = assignment, originalActorId = actor, point }, Json))).ToLowerInvariant();

    public static Guid? DescriptorPointId(JsonElement value)
    {
        if (!value.TryGetProperty("pointResourceId", out var property) || property.ValueKind == JsonValueKind.Null) return null;
        if (property.ValueKind != JsonValueKind.String || !property.TryGetGuid(out var id) || id == Guid.Empty)
            throw new ArgumentException("An explicit point descriptor identity is required.");
        return id;
    }

    // Checks transport shape only. Authority, evidence and command dependencies come from server admission.
    public static void ValidateShape(OfflineFieldPointPayload point, string kind, Guid origin, Guid assignment)
    {
        ArgumentNullException.ThrowIfNull(point);
        if (point.PointId == Guid.Empty || Kind(point.Action) != kind || point.Body.ValueKind != JsonValueKind.Object ||
            point.Captures is null || point.Captures.Length > 10 || point.Body.GetRawText().Length > 131072)
            throw new ArgumentException("A bounded typed point payload is required.");
        if (point.Action is "start" or "finish"
            ? point.OccurredAt is null || point.OccurredAt == default(DateTimeOffset) || point.OccurredAt.Value.Offset != TimeSpan.Zero
            : point.OccurredAt is not null)
            throw new ArgumentException("Execution needs its explicit claimed UTC time; it is not a verified clock.");
        RejectDuplicateProperties(point.Body);
        bool IsGuid(string name, Guid value) => point.Body.TryGetProperty(name, out var property) &&
            property.ValueKind == JsonValueKind.String && property.TryGetGuid(out var id) && id == value;
        if (point.Action == "record"
            ? point.PointId != origin || !IsGuid("clientObservationId", point.PointId) || !IsGuid("assignmentId", assignment)
            : !IsGuid("originId", origin))
            throw new ArgumentException("Point command identity differs from its envelope.");
        if (point.Action is "start" or "finish" or "record" && point.Captures.Length != 0 ||
            point.Action is "source" or "incident" or "submit" && point.Captures.Length > 5)
            throw new ArgumentException("Unexpected capture set for this point action.");
        var ids = new HashSet<Guid>(); var hashes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var capture in point.Captures)
        {
            if (capture is null || capture.CaptureOriginId == Guid.Empty || !ids.Add(capture.CaptureOriginId) ||
                capture.ChecksumSha256 is not { Length: 64 } || capture.ChecksumSha256.Any(c => !char.IsAsciiHexDigit(c)) ||
                !hashes.Add(capture.ChecksumSha256) || capture.MediaType is not ("image/png" or "image/jpeg") || capture.SizeBytes < 1 ||
                capture.Purpose is not ("BEFORE" or "MEASUREMENT" or "AFTER") ||
                (point.Action == "source" && capture.Purpose != "BEFORE") ||
                (point.Action == "assess" && capture.Purpose == "AFTER") ||
                (point.Action is "submit" or "incident" && capture.Purpose != "AFTER") ||
                capture.Facts is { ValueKind: not JsonValueKind.Object } || capture.Facts?.GetRawText().Length > 8192)
                throw new ArgumentException("Invalid point capture declaration.");
            if (capture.Facts is { } facts) RejectDuplicateProperties(facts);
        }
    }

    // Typed deserialization is case-insensitive. Reject ambiguity at every depth before hashing or applying it.
    private static void RejectDuplicateProperties(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var property in value.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw new ArgumentException("Duplicate point command properties are not allowed.");
                RejectDuplicateProperties(property.Value);
            }
        }
        else if (value.ValueKind == JsonValueKind.Array)
            foreach (var item in value.EnumerateArray()) RejectDuplicateProperties(item);
    }
}
