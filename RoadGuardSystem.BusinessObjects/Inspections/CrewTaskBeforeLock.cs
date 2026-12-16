using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using RoadGuardSystem.BusinessObjects.Offline;

namespace RoadGuardSystem.BusinessObjects.Inspections;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CrewTaskBeforeLockProof(
    [property: JsonRequired] DateTimeOffset LockedAt,
    [property: JsonRequired] string Signature);

public sealed record CrewTaskBeforeLockScope(Guid ProjectId, Guid TaskId, Guid AssignmentId, Guid CrewId,
    Guid DeviceRegistrationId, Guid DeviceId, Guid SnapshotId, Guid RevisionId, Guid TimeAnchorId, int Round,
    Guid ClientResultId, Guid? DefectId, Guid? LocalDefectId, Guid? VerificationTargetId);

public sealed record CrewTaskBeforeLockCapture(Guid OriginId, Guid CaptureOriginId, string SignedPayloadSha256);

public static class CrewTaskBeforeLock
{

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    // The lock is a separate device claim over the exact v3 photo envelopes. Its bytes
    // exclude mutable upload IDs and are independent of the order in which photos sync.
    public static byte[] CanonicalClaim(CrewTaskBeforeLockScope scope, DateTimeOffset lockedAt,
        IReadOnlyList<CrewTaskBeforeLockCapture> captures)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(captures);
        if (lockedAt == default || scope.Round < 1 || new[] { scope.ProjectId, scope.TaskId, scope.AssignmentId,
                scope.CrewId, scope.DeviceRegistrationId, scope.DeviceId, scope.SnapshotId, scope.RevisionId,
                scope.TimeAnchorId, scope.ClientResultId }.Contains(Guid.Empty) ||
            scope.DefectId == Guid.Empty || scope.LocalDefectId == Guid.Empty || scope.VerificationTargetId == Guid.Empty ||
            !CrewResultRules.IsValidPhotoCount(captures.Count) ||
            captures.Any(capture => capture is null || capture.OriginId == Guid.Empty || capture.CaptureOriginId == Guid.Empty ||
                capture.SignedPayloadSha256 is not { Length: 64 } || capture.SignedPayloadSha256.Any(c =>
                    c is not (>= '0' and <= '9') and not (>= 'a' and <= 'f'))) ||
            captures.Select(capture => capture.OriginId).Distinct().Count() != captures.Count ||
            captures.Select(capture => capture.CaptureOriginId).Distinct().Count() != captures.Count)
            throw new ArgumentException("The signed BEFORE lock has invalid scope or captures.");

        return JsonSerializer.SerializeToUtf8Bytes(new
        {
            purpose = "roadguard.crew-task.before-lock.v1",
            scope,
            lockedAt = lockedAt.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
            captures = captures.OrderBy(capture => capture.CaptureOriginId.ToString("D"), StringComparer.Ordinal)
        }, Json);
    }

    public static void Verify(CrewTaskBeforeLockScope scope, CrewTaskBeforeLockProof proof,
        IReadOnlyList<CrewTaskBeforeLockCapture> captures, string signingPublicKey)
    {
        ArgumentNullException.ThrowIfNull(proof);
        OfflinePackageAuthentication.VerifyClaim(CanonicalClaim(scope, proof.LockedAt, captures), proof.Signature, signingPublicKey);
    }
}
