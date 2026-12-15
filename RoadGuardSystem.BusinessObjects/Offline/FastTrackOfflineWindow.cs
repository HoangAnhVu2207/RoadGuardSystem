namespace RoadGuardSystem.BusinessObjects.Offline;

public static class FastTrackOfflineWindow
{
    public const string SyncDeadlineExceeded = "fast_track_offline_sync_deadline_exceeded";

    public static string? Evaluate(DateTimeOffset issuedAt, DateTimeOffset executionExpiresAt, DateTimeOffset? legacySyncDueAt,
        DateTimeOffset receivedAt, DateTimeOffset claimedStart, DateTimeOffset claimedFinish,
        OfflineTimeAssessment? start, OfflineTimeAssessment? finish)
    {
        if (start is not { Status: "CONSISTENT_UNDER_ASSUMPTIONS", EstimatedAt: { } estimatedStart } ||
            finish is not { Status: "CONSISTENT_UNDER_ASSUMPTIONS", EstimatedAt: { } estimatedFinish } ||
            claimedFinish < claimedStart || estimatedFinish < estimatedStart ||
            claimedFinish > receivedAt || estimatedFinish > receivedAt)
            return "fast_track_offline_time_unproven";
        if (claimedStart < issuedAt || estimatedStart < issuedAt ||
            claimedStart >= executionExpiresAt || estimatedStart >= executionExpiresAt)
            return "fast_track_offline_execution_expired";

        if (legacySyncDueAt is { } syncDueAt)
        {
            if (claimedFinish >= executionExpiresAt || estimatedFinish >= executionExpiresAt)
                return "fast_track_offline_execution_expired";
            if (receivedAt >= syncDueAt)
                return SyncDeadlineExceeded;
        }
        return null;
    }
}
