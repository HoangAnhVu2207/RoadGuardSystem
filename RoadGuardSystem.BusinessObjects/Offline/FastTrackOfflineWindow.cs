namespace RoadGuardSystem.BusinessObjects.Offline;

public static class FastTrackOfflineWindow
{
    public const string SyncDeadlineExceeded = "fast_track_offline_sync_deadline_exceeded";

    public static string? Evaluate(DateTimeOffset issuedAt, DateTimeOffset executionExpiresAt, DateTimeOffset syncDueAt,
        DateTimeOffset receivedAt, DateTimeOffset claimedStart, DateTimeOffset claimedFinish,
        OfflineTimeAssessment? start, OfflineTimeAssessment? finish)
    {
        if (start is not { Status: "CONSISTENT_UNDER_ASSUMPTIONS", EstimatedAt: { } estimatedStart } ||
            finish is not { Status: "CONSISTENT_UNDER_ASSUMPTIONS", EstimatedAt: { } estimatedFinish } ||
            claimedFinish < claimedStart || estimatedFinish < estimatedStart ||
            claimedFinish > receivedAt || estimatedFinish > receivedAt)
            return "fast_track_offline_time_unproven";
        if (claimedStart < issuedAt || estimatedStart < issuedAt ||
            claimedFinish >= executionExpiresAt || estimatedFinish >= executionExpiresAt)
            return "fast_track_offline_execution_expired";
        return receivedAt >= syncDueAt ? SyncDeadlineExceeded : null;
    }
}
