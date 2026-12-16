using RoadGuardSystem.DTOs.Offline;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Offline;
using System.Security.Cryptography;
using System.Text.Json;

namespace RoadGuardSystem.Services.Offline;

public static class OfflineWorkflowEngine
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // This branch is fed only by a repository-loaded canonical row and its actual typed effect.
    // It does not prove the current transport signature, receiver scope or grant.
    public static OfflineOperationDescriptor DescribeHistoricalStart(OfflineOperationInput operation,
        FieldInspectionOperationOrigin canonical, FieldTaskStartOrigin start)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(canonical);
        ArgumentNullException.ThrowIfNull(start);
        var body = operation.FieldStart;
        if (operation.SchemaVersion != 1 || operation.Kind != "FIELD_START" || body is null ||
            operation.FieldAction is not null || operation.FieldSubmission is not null || operation.Repair is not null || operation.CrewCapture is not null ||
            new[] { operation.OriginId, operation.EffectId, operation.OriginalActorId, operation.SourceDeviceId,
                operation.SnapshotId, operation.TaskId, operation.AssignmentId }.Any(id => id == Guid.Empty) ||
            operation.Dependencies is null || operation.Dependencies.Length > 1000 ||
            operation.Dependencies.Any(id => id == Guid.Empty || id == operation.OriginId) ||
            operation.Dependencies.Distinct().Count() != operation.Dependencies.Length ||
            canonical.SchemaVersion != 1 || canonical.Kind != "FIELD_START" || start.OperationKind != "FIELD_START" ||
            canonical.ProjectId != start.ProjectId || canonical.Id != start.OperationOriginId ||
            canonical.OriginId != operation.OriginId || start.OriginId != operation.OriginId || body.OriginId != operation.OriginId ||
            canonical.EffectId != start.Id || operation.EffectId != start.Id ||
            canonical.TaskId != operation.TaskId || start.TaskId != operation.TaskId ||
            start.AssignmentId != operation.AssignmentId || canonical.OriginalActorId != operation.OriginalActorId ||
            start.OriginalActorId != operation.OriginalActorId || canonical.DeviceId != start.DeviceId || body.DeviceId != start.DeviceId ||
            !string.Equals(canonical.ContentHash, start.ContentHash, StringComparison.Ordinal) ||
            !string.Equals(operation.CorePayloadHash, canonical.ContentHash, StringComparison.Ordinal) ||
            !string.Equals(FieldCoreHash(operation), canonical.ContentHash, StringComparison.Ordinal))
            throw new ArgumentException("Historical replay requires the exact canonical row and typed effect.", nameof(operation));
        try
        {
            if (Convert.FromBase64String(operation.TaskVersion).Length != 8)
                throw new ArgumentException("A task version is required.", nameof(operation));
        }
        catch (FormatException exception)
        {
            throw new ArgumentException("Task version is malformed.", nameof(operation), exception);
        }
        return new(operation.OriginId, start.Id, operation.Kind, EnvelopeHash(operation), canonical.ContentHash,
            operation.TaskId, operation.AssignmentId, operation.SnapshotId, null);
    }
    public static string FieldCoreHash(OfflineOperationInput operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        return operation.Kind switch
        {
            "FIELD_ACCEPT" when operation.FieldAction is not null => Hash(new { id = operation.TaskId, input = operation.FieldAction, operation.OriginalActorId }),
            "FIELD_START" when operation.FieldStart is not null => Hash(new { id = operation.TaskId, input = operation.FieldStart, operation.OriginalActorId }),
            "FIELD_SUBMISSION" when operation.FieldSubmission is not null => Hash(new { id = operation.TaskId, input = operation.FieldSubmission, operation.OriginalActorId }),
            _ => throw new ArgumentException("A typed FIELD body is required.", nameof(operation))
        };
    }
    public static string EnvelopeHash(OfflineOperationInput operation) => Hash(operation);
    public static string CrewCaptureCoreHash(CrewTaskCaptureDeclaration capture) => Hash(capture);

    public static OfflineOperationDescriptor Describe(OfflineOperationInput operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        if (operation.SchemaVersion is not (1 or 2 or 3) ||
            (operation.SchemaVersion == 3) != (operation.CrewCapture is not null) || operation.SchemaVersion == 1 && operation.TimeObservation is not null ||
            operation.OriginId == Guid.Empty || operation.EffectId != operation.OriginId ||
            operation.OriginalActorId == Guid.Empty || operation.SourceDeviceId == Guid.Empty || operation.TaskId == Guid.Empty ||
            operation.AssignmentId == Guid.Empty || operation.SnapshotId == Guid.Empty || operation.Dependencies is null ||
            operation.Dependencies.Length > 1000 || operation.Dependencies.Any(x => x == Guid.Empty || x == operation.OriginId) ||
            operation.Dependencies.Distinct().Count() != operation.Dependencies.Length ||
            operation.CorePayloadHash is null || operation.CorePayloadHash.Length != 64 || operation.CorePayloadHash.Any(x => !char.IsAsciiHexDigit(x)))
            throw new ArgumentException("The typed offline envelope is invalid.", nameof(operation));
        if (operation.SchemaVersion == 2 && operation.Kind is not ("REPAIR_EXECUTION_START" or "REPAIR_EXECUTION_FINISH") ||
            operation.TimeObservation is { } timing && (timing.AnchorId == Guid.Empty || timing.AnchorVersion is not { Length: 64 } ||
                timing.AnchorVersion.Any(c => !char.IsAsciiHexDigit(c)) || timing.Unit != "MILLISECONDS" ||
                !OfflineTimeEvaluator.ContinuityShape(timing.ContinuityKind, timing.ContinuityValue)))
            throw new ArgumentException("Invalid versioned time observation.", nameof(operation));
        try { if (Convert.FromBase64String(operation.TaskVersion).Length != 8) throw new ArgumentException("A task version is required."); }
        catch (FormatException exception) { throw new ArgumentException("Task version is malformed.", nameof(operation), exception); }
        if (operation.CrewCapture is { } capture)
        {
            if (operation.Kind != "CREW_TASK_CAPTURE" || operation.FieldAction is not null ||
                operation.FieldStart is not null || operation.FieldSubmission is not null || operation.Repair is not null ||
                operation.TimeObservation is not null || operation.ClaimedFinishedAt is not null ||
                operation.Dependencies.Length != 0 || operation.OriginId == capture.ClientResultId ||
                !ValidCrewCapture(capture) || operation.CorePayloadHash != CrewCaptureCoreHash(capture))
                throw new ArgumentException("Invalid signed Crew capture.", nameof(operation));
        }
        else if (operation.Kind is "FIELD_ACCEPT" or "FIELD_START" or "FIELD_SUBMISSION")
        {
            var validBody = operation.Kind == "FIELD_ACCEPT"
                ? operation.FieldAction is not null && operation.FieldStart is null && operation.FieldSubmission is null &&
                  operation.FieldAction.AssignedToUserId is null && operation.FieldAction.Handover is null &&
                  !string.IsNullOrWhiteSpace(operation.FieldAction.Reason) && operation.FieldAction.Reason.Length <= 2000
                : operation.Kind == "FIELD_START"
                ? operation.FieldStart is not null && operation.FieldSubmission is null && operation.FieldStart.OriginId == operation.OriginId && operation.FieldStart.DeviceId == operation.SourceDeviceId
                : operation.FieldSubmission is not null && operation.FieldStart is null && operation.FieldSubmission.OriginId == operation.OriginId && operation.FieldSubmission.DeviceId == operation.SourceDeviceId;
            if (!validBody || operation.Kind != "FIELD_ACCEPT" && operation.FieldAction is not null || operation.Repair is not null ||
                !string.Equals(FieldCoreHash(operation), operation.CorePayloadHash, StringComparison.Ordinal))
                throw new ArgumentException("FIELD body does not match the signed envelope.", nameof(operation));
        }
        else
        {
            var repair = operation.Repair;
            var matched = repair is not null && repair.ResourceId != Guid.Empty && (operation.Kind switch
            {
                "REPAIR_ASSESSMENT" => repair.Action == "assessment" && repair.Assessment is not null &&
                    repair.Start is null && repair.Finish is null && repair.Assessment.OriginId == operation.OriginId &&
                    repair.Assessment.DeviceId == operation.SourceDeviceId && repair.Assessment.FieldFirstStartId != Guid.Empty,
                "REPAIR_EXECUTION_START" => repair.Action == "execution-start" && repair.Start is not null &&
                    repair.Assessment is null && repair.Finish is null && repair.Start.OriginId == operation.OriginId &&
                    repair.Start.DeviceId == operation.SourceDeviceId && repair.Start.FieldFirstStartId != Guid.Empty &&
                    repair.Start.AssessmentId != Guid.Empty,
                "REPAIR_EXECUTION_FINISH" => repair.Action == "execution-finish" && repair.Finish is not null &&
                    repair.Start is null && repair.Assessment is null && repair.Finish.OriginId == operation.OriginId &&
                    repair.Finish.DeviceId == operation.SourceDeviceId && repair.Finish.ExecutionStartId != Guid.Empty,
                _ => false
            });
            if (!matched || operation.FieldStart is not null || operation.FieldSubmission is not null || operation.FieldAction is not null)
                throw new ArgumentException("A single matched typed repair body is required.", nameof(operation));
            // The actual H4 adapter separately recomputes its canonical hash and validates loaded business scope.
        }
        return new(operation.OriginId, operation.EffectId, operation.Kind, EnvelopeHash(operation), operation.CorePayloadHash,
            operation.TaskId, operation.AssignmentId, operation.SnapshotId, operation.Repair?.ResourceId);
    }
    private static bool ValidCrewCapture(CrewTaskCaptureDeclaration capture)
        => capture.RevisionId != Guid.Empty && capture.TimeAnchorId != Guid.Empty && capture.Round > 0 &&
            capture.ClientResultId != Guid.Empty && capture.CaptureOriginId != Guid.Empty &&
            capture.Purpose is "BEFORE" or "AFTER" or CrewTaskCaptureDeclaration.CurrentConditionPurpose && capture.CapturedAt != default &&
            capture.MediaType is "image/jpeg" or "image/png" && capture.SizeBytes is > 0 and <= 20 * 1024 * 1024 &&
            capture.ChecksumSha256 is { Length: 64 } && capture.ChecksumSha256.All(ch =>
                ch is (>= 'a' and <= 'f') or (>= '0' and <= '9')) &&
            (capture.Purpose == "AFTER" && capture.Latitude is null && capture.Longitude is null && capture.AccuracyMeters is null ||
                capture.Latitude is >= -90 and <= 90 && capture.Longitude is >= -180 and <= 180 &&
                capture.AccuracyMeters is >= 0 and <= 60);

    public static byte[] CanonicalManifest(Guid projectId, Guid batchId, Guid sourceRegistrationId,
        IReadOnlyList<OfflineOperationDescriptor> descriptors)
    {
        ArgumentNullException.ThrowIfNull(descriptors);
        if (projectId == Guid.Empty || batchId == Guid.Empty || sourceRegistrationId == Guid.Empty || descriptors.Count is < 1 or > 1000 ||
            descriptors.Any(x => x is null) || descriptors.Select(x => x.OriginId).Distinct().Count() != descriptors.Count)
            throw new ArgumentException("A bounded unique descriptor set is required.", nameof(descriptors));
        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            schemaVersion = 1,
            projectId,
            sourceBatchId = batchId,
            sourceDeviceRegistrationId = sourceRegistrationId,
            items = descriptors.OrderBy(x => x.OriginId.ToString("N"), StringComparer.Ordinal).ToArray()
        }, Json);
    }
    public static byte[] CanonicalAttachedPayload(Guid sourceBatchId, Guid sourceRegistrationId,
        OfflineOperationInput[] operations, string sourceSignature)
    {
        if (sourceBatchId == Guid.Empty || sourceRegistrationId == Guid.Empty || string.IsNullOrWhiteSpace(sourceSignature))
            throw new ArgumentException("A signed source batch is required.");
        ValidateOperations(operations);
        return JsonSerializer.SerializeToUtf8Bytes(new OfflineSignedBatchInput(sourceBatchId, sourceRegistrationId, operations, sourceSignature), Json);
    }
    public static Guid[] ReadyOrigins(OfflineOperationInput[] operations, IReadOnlyDictionary<Guid, string> results)
    {
        ValidateOperations(operations); ArgumentNullException.ThrowIfNull(results);
        return operations.Where(x => !results.ContainsKey(x.OriginId) && x.Dependencies.All(id => results.TryGetValue(id, out var state) && state is "COMMITTED" or "REPLAYED"))
            .Select(x => x.OriginId).ToArray();
    }
    public static string SyncLateness(DateTimeOffset? independentlyVerifiedFinishedAt, DateTimeOffset receivedAt)
    {
        if (receivedAt == default) throw new ArgumentException("Server receive time is required.", nameof(receivedAt));
        return independentlyVerifiedFinishedAt.HasValue
            ? receivedAt < independentlyVerifiedFinishedAt.Value.AddHours(24) ? "ON_TIME" : "LATE"
            : "UNKNOWN";
    }
    private static void ValidateOperations(OfflineOperationInput[] operations)
    {
        ArgumentNullException.ThrowIfNull(operations);
        if (operations.Length is < 1 or > 1000 || operations.Any(x => x is null) || operations.Select(x => x.OriginId).Distinct().Count() != operations.Length)
            throw new ArgumentException("A bounded unique operation batch is required.", nameof(operations));
        foreach (var operation in operations) _ = Describe(operation);
    }
    private static string Hash(object value) => Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(value, Json))).ToLowerInvariant();
}
