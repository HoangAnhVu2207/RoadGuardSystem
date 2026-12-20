using RoadGuardSystem.BusinessObjects.Offline;

namespace RoadGuardSystem.BusinessObjects.Repairs;

// Digital source reconciliation only. Even server-observed button presses do not attest physical work.
public sealed record FastTrackTimeReconciliation(string EventPattern, string Status, string SuggestedAction,
    string StartSource, string FinishSource, bool OriginalTimeVerified = false,
    string PhysicalExecutionTime = "NOT_VERIFIED", bool TimingExceptionRequired = false);

// Retained server facts, independent of a native RepairItem or a new field point.
public sealed record FastTrackReconciliationEvent(RepairTimeProvenance Provenance, DateTimeOffset? VerifiedAt,
    DateTimeOffset ReceivedAt, DateTimeOffset ClaimedAt);

public static class FastTrackTimeReconciler
{
    public static FastTrackTimeReconciliation EvaluateOfflineAuthority(DateTimeOffset issuedAt, DateTimeOffset executionExpiresAt,
        DateTimeOffset syncDueAt, DateTimeOffset batchReceivedAt, RepairExecutionStart start, RepairExecutionFinish finish,
        OfflineTimeAssessment? startEstimate, OfflineTimeAssessment? finishEstimate)
    {
        if (start.TimeProvenance != RepairTimeProvenance.Uncertain || finish.TimeProvenance != RepairTimeProvenance.Uncertain ||
            start.VerifiedOriginalAt is not null || finish.VerifiedOriginalAt is not null || finish.ExecutionStartId != start.Id ||
            start.ServerReceivedAt < batchReceivedAt || finish.ServerReceivedAt < start.ServerReceivedAt)
            return new("FULL_SIGNED", "SOURCE_CONTRADICTORY", "RESOLVE_SOURCE_CONFLICT", "SIGNED_CLAIM", "SIGNED_CLAIM");
        var code = FastTrackOfflineWindow.Evaluate(issuedAt, executionExpiresAt, syncDueAt, batchReceivedAt,
            start.ClaimedAt, finish.ClaimedAt, startEstimate, finishEstimate);
        return code is null
            ? new("FULL_SIGNED", "OFFLINE_AUTHORITY_BATCH_ADMITTED", "EXPLICIT_RECONCILED_RESULT_REVIEW",
                "SIGNED_CLAIM", "SIGNED_CLAIM", TimingExceptionRequired: true)
            : new("FULL_SIGNED", code, "RESOLVE_SOURCE_CONFLICT", "SIGNED_CLAIM", "SIGNED_CLAIM");
    }

    public static FastTrackTimeReconciliation Evaluate(DateTimeOffset? windowStart, DateTimeOffset? windowEnd,
        RepairExecutionStart? start, RepairExecutionFinish? finish, bool timeMetadataConflict = false)
    {
        return EvaluateFacts(windowStart, windowEnd,
            start is null ? null : new(start.TimeProvenance, start.VerifiedOriginalAt, start.ServerReceivedAt, start.ClaimedAt),
            finish is null ? null : new(finish.TimeProvenance, finish.VerifiedOriginalAt, finish.ServerReceivedAt, finish.ClaimedAt),
            start is not null && finish?.ExecutionStartId == start.Id, timeMetadataConflict);
    }

    public static FastTrackTimeReconciliation EvaluateFacts(DateTimeOffset? windowStart, DateTimeOffset? windowEnd,
        FastTrackReconciliationEvent? start, FastTrackReconciliationEvent? finish, bool dependencyMatches, bool timeMetadataConflict = false)
    {
        var a = Source(start?.Provenance, start?.VerifiedAt, start?.ReceivedAt);
        var b = Source(finish?.Provenance, finish?.VerifiedAt, finish?.ReceivedAt);
        var pattern = start is null || finish is null ? "INCOMPLETE" : a == "SERVER_ONLINE" && b == "SERVER_ONLINE" ? "ONLINE" :
            a == "SIGNED_CLAIM" && b == "SIGNED_CLAIM" ? "FULL_SIGNED" : "MIXED";
        FastTrackTimeReconciliation Result(string status, string action, bool exception = false) => new(pattern, status, action, a, b, TimingExceptionRequired: exception);
        if (start is null) return Result("START_SOURCE_REQUIRED", "RECOVER_ORIGINAL_START_SOURCE");
        if (finish is null) return Result("FINISH_SOURCE_REQUIRED", "SYNC_OR_RECORD_ORIGINAL_FINISH");
        if (timeMetadataConflict || a == "INVALID" || b == "INVALID" || !dependencyMatches || finish.ReceivedAt < start.ReceivedAt)
            return Result("SOURCE_CONTRADICTORY", "RESOLVE_SOURCE_CONFLICT");
        if (windowStart is not { } from || windowEnd is not { } to || from >= to)
            return Result("AUTHORITY_WINDOW_UNPROVEN", "RECOVER_AUTHORITY_SOURCE");
        // A late new START cannot establish old permission from a device clock or this result-review policy.
        if (start.ReceivedAt < from || start.ReceivedAt >= to)
            return Result("START_ADMISSION_OUTSIDE_WINDOW", "RESOLVE_ORIGINAL_START_AUTHORITY");
        var declaredStart = start.VerifiedAt ?? start.ClaimedAt;
        var declaredFinish = finish.VerifiedAt ?? finish.ClaimedAt;
        if (declaredStart < from || declaredStart > start.ReceivedAt || declaredFinish < declaredStart ||
            declaredFinish > finish.ReceivedAt || declaredFinish >= to)
            return Result("DECLARATION_OUTSIDE_WINDOW_OR_ORDER", "RESOLVE_TIME_DECLARATION");
        if (pattern == "ONLINE") return Result("SERVER_EVENTS_IN_WINDOW", "USE_STANDARD_REVIEW");
        return finish.ReceivedAt >= to
            ? Result("FINISH_RECEIVED_AFTER_WINDOW", "EXPLICIT_RECONCILED_RESULT_REVIEW", true)
            : Result("ADMISSIONS_IN_WINDOW", "EXPLICIT_RECONCILED_RESULT_REVIEW", true);
    }

    private static string Source(RepairTimeProvenance? provenance, DateTimeOffset? verified, DateTimeOffset? received)
        => provenance is null ? "MISSING" : provenance == RepairTimeProvenance.Uncertain && verified is null ? "SIGNED_CLAIM" :
            provenance == RepairTimeProvenance.VerifiedOnline && verified == received && verified is not null ? "SERVER_ONLINE" : "INVALID";
}
