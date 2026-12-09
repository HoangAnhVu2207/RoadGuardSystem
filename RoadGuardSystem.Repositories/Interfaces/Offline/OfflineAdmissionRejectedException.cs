namespace RoadGuardSystem.Repositories.Offline;

// Finite scope/identity rejection only; unexpected SQL/storage/cancellation faults are never an ACK.
public sealed class OfflineAdmissionRejectedException(int status, string code) : Exception(code)
{
    internal const string FastTrackExpiryCode = "fast_track_offline_authority_not_activated";
    internal const string FastTrackExpiryOnlyOutcome = """{"fastTrackExpiryOnly":true}""";
    internal bool FastTrackExpiryOnly { get; init; }

    public int Status { get; } = status;
    public string Code { get; } = code;
}
