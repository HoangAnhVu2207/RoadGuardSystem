using System.Text.Json.Serialization;

namespace RoadGuardSystem.BusinessObjects.Offline;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfflineTimeAnchorInput(Guid DeviceRegistrationId, long? RequestSentMonotonicMilliseconds,
    string Unit, string ContinuityKind, string? ContinuityValue);

public sealed record OfflineTimeAnchor(Guid Id, int SchemaVersion, Guid ProjectId, Guid ActorId,
    Guid DeviceRegistrationId, Guid DeviceId, int DeviceRevision, string KeyFingerprint,
    DateTimeOffset ServerObservedAt, DateTimeOffset ServerIssuedAt, long? RequestSentMonotonicMilliseconds,
    string Unit, string ContinuityKind, string? ContinuityValue, string Version,
    string Validity = "CURRENT_DEVICE_REGISTRATION", DateTimeOffset? ExpiresAt = null);

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record OfflineTimeObservation(Guid AnchorId, string AnchorVersion, string Unit,
    long? AnchorReceivedMonotonicMilliseconds, long? EventMonotonicMilliseconds,
    string ContinuityKind, string? ContinuityValue, bool OriginalExchangeObserved = false);

public sealed record OfflineTimeAssessment(string Algorithm, int SchemaVersion, string Status,
    string[] Reasons, Guid? AnchorId, string? AnchorVersion, OfflineTimeObservation? SignedObservation,
    DateTimeOffset ServerObservedAt, DateTimeOffset? EstimatedAt = null,
    long? RoundTripMilliseconds = null, double? ServerProcessingMilliseconds = null, double? ClaimedMinusEstimateMilliseconds = null,
    double? UncertaintyMilliseconds = null, string UncertaintyStatus = "UNKNOWN",
    string Trust = "UNATTESTED_DEVICE_ESTIMATE", bool OriginalTimeVerified = false, Guid? AdmissionId = null);

// Conditional arithmetic over authenticated declarations; NOT a physical event/time verifier.
public sealed class OfflineTimeEvaluator(TimeProvider clock)
{
    public const string Algorithm = "OFFLINE_MONOTONIC_ESTIMATE_V1";
    public static bool ContinuityShape(string kind, string? value) => kind == "UNAVAILABLE" ? value is null :
        kind == "ANDROID_BOOT_COUNT" && value is { Length: > 0 and <= 10 } &&
        value.All(char.IsAsciiDigit) && int.TryParse(value, out var count) && count >= 0;

    public OfflineTimeAssessment Evaluate(OfflineTimeAnchor? anchor, OfflineTimeObservation? observation,
        bool sourceAllowed, DateTimeOffset claimedAt, OfflineTimeObservation? precedingStart = null,
        bool requireStart = false)
    {
        var observed = clock.GetUtcNow();
        OfflineTimeAssessment Result(string status, params string[] reasons) => new(Algorithm, 1, status,
            reasons, observation?.AnchorId, observation?.AnchorVersion, observation, observed);
        if (observation is null) return Result("METADATA_MISSING", "TIME_METADATA_NOT_PROVIDED");
        if (anchor is null || !sourceAllowed || observation.AnchorId != anchor.Id || observation.AnchorVersion != anchor.Version)
            return Result("SOURCE_INVALID", "TIME_ANCHOR_INVALID_OR_REVOKED");
        if (observation.Unit != "MILLISECONDS" || anchor.Unit != "MILLISECONDS")
            return Result("SOURCE_INVALID", "TIME_UNIT_UNSUPPORTED");
        if (anchor.ServerObservedAt > anchor.ServerIssuedAt || anchor.ServerIssuedAt > observed)
            return Result("CONTRADICTORY", "SERVER_OBSERVATION_ORDER_INVALID");
        if (!observation.OriginalExchangeObserved) return Result("INSUFFICIENT", "ORIGINAL_ANCHOR_EXCHANGE_UNOBSERVED");
        if (anchor.ContinuityKind == "UNAVAILABLE" || observation.ContinuityKind == "UNAVAILABLE" ||
            anchor.ContinuityValue is null || observation.ContinuityValue is null)
            return Result("INSUFFICIENT", "CONTINUITY_UNAVAILABLE");
        if (anchor.ContinuityKind != observation.ContinuityKind || anchor.ContinuityValue != observation.ContinuityValue)
            return Result("INSUFFICIENT", "CONTINUITY_LOST");
        if (anchor.RequestSentMonotonicMilliseconds is not long sent ||
            observation.AnchorReceivedMonotonicMilliseconds is not long received || observation.EventMonotonicMilliseconds is not long at)
            return Result("INSUFFICIENT", "MONOTONIC_METADATA_INCOMPLETE");
        if (sent < 0 || received < 0 || at < 0 || received < sent || at < received)
            return Result("CONTRADICTORY", "MONOTONIC_ORDER_INVALID");
        if (requireStart)
        {
            if (precedingStart is null) return Result("INSUFFICIENT", "START_TIME_METADATA_MISSING");
            if (precedingStart.ContinuityKind != observation.ContinuityKind || precedingStart.ContinuityValue != observation.ContinuityValue)
                return Result("INSUFFICIENT", "EXECUTION_CONTINUITY_LOST");
            if (precedingStart.EventMonotonicMilliseconds is not long start) return Result("INSUFFICIENT", "START_TIME_METADATA_INCOMPLETE");
            if (at < start) return Result("CONTRADICTORY", "EXECUTION_MONOTONIC_ORDER_INVALID");
        }
        try
        {
            var roundTrip = checked(received - sent);
            var processingTicks = (anchor.ServerIssuedAt - anchor.ServerObservedAt).Ticks;
            var roundTripTicks = checked(roundTrip * TimeSpan.TicksPerMillisecond);
            if (roundTripTicks < processingTicks) return Result("CONTRADICTORY", "ROUND_TRIP_BELOW_SERVER_PROCESSING");
            // NTP-like midpoint projection. Symmetric unobserved delay and nominal clock rate
            // are assumptions only. Unknown delay asymmetry/drift prevents a finite error bound.
            var deltaTicks = checked(checked(at - received) * TimeSpan.TicksPerMillisecond);
            var estimate = anchor.ServerIssuedAt.AddTicks(checked(deltaTicks + (roundTripTicks - processingTicks) / 2));
            if (estimate > observed) return Result("CONTRADICTORY", "ESTIMATE_AFTER_SERVER_OBSERVATION");
            return Result("CONSISTENT_UNDER_ASSUMPTIONS", "UNATTESTED_CONTINUITY", "CLOCK_DRIFT_UNKNOWN", "NETWORK_ASYMMETRY_UNKNOWN") with
            {
                EstimatedAt = estimate,
                RoundTripMilliseconds = roundTrip,
                ServerProcessingMilliseconds = TimeSpan.FromTicks(processingTicks).TotalMilliseconds,
                ClaimedMinusEstimateMilliseconds = (claimedAt - estimate).TotalMilliseconds
            };
        }
        catch (Exception error) when (error is OverflowException or ArgumentOutOfRangeException)
        { return Result("CONTRADICTORY", "MONOTONIC_ARITHMETIC_OVERFLOW"); }
    }
}
