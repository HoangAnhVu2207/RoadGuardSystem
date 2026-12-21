using System.Text.Json;
using RoadGuardSystem.BusinessObjects.Offline;
using RoadGuardSystem.BusinessObjects.Repairs;
using Xunit;

namespace RoadGuardSystem.UnitTests.Repairs;

public sealed class FastTrackTimeReconciliationTests
{
    private static readonly DateTimeOffset From = new(2026, 12, 7, 0, 0, 0, TimeSpan.Zero);
    private static readonly Guid StartId = Guid.NewGuid();
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    [Theory]
    [InlineData(90, "OFFLINE_AUTHORITY_BATCH_ADMITTED")]
    [InlineData(120, "fast_track_offline_sync_deadline_exceeded")]
    public void OfflineAuthorityUsesBatchReceiptAndKeepsOriginalTimeUnverified(int receivedMinutes, string status)
    {
        var start = Start(false) with { ServerReceivedAt = From.AddHours(3) };
        var finish = Finish(false, 180);
        var received = From.AddMinutes(receivedMinutes);
        OfflineTimeAssessment Estimate(DateTimeOffset time) => new(OfflineTimeEvaluator.Algorithm, 1,
            "CONSISTENT_UNDER_ASSUMPTIONS", [], null, null, null, received, time);
        var result = FastTrackTimeReconciler.EvaluateOfflineAuthority(From, From.AddHours(1), From.AddHours(2), received,
            start, finish, Estimate(start.ClaimedAt), Estimate(finish.ClaimedAt));
        Assert.Equal(status, result.Status);
        Assert.False(result.OriginalTimeVerified);
        Assert.Equal("NOT_VERIFIED", result.PhysicalExecutionTime);
        Assert.Equal(receivedMinutes == 90, result.TimingExceptionRequired);
    }

    [Theory]
    [InlineData("FULL_SIGNED", false, false, 30, "ADMISSIONS_IN_WINDOW")]
    [InlineData("MIXED", true, false, 30, "ADMISSIONS_IN_WINDOW")]
    [InlineData("MIXED", false, true, 30, "ADMISSIONS_IN_WINDOW")]
    [InlineData("ONLINE", true, true, 30, "SERVER_EVENTS_IN_WINDOW")]
    [InlineData("FULL_SIGNED", false, false, 61, "FINISH_RECEIVED_AFTER_WINDOW")]
    [InlineData("MIXED", true, false, 61, "FINISH_RECEIVED_AFTER_WINDOW")]
    public void ReconcilesDigitalSourcesWithoutCertifyingPhysicalOccurrence(string pattern, bool onlineStart,
        bool onlineFinish, int finishReceivedMinutes, string status)
    {
        var result = FastTrackTimeReconciler.Evaluate(From, From.AddHours(1), Start(onlineStart), Finish(onlineFinish, finishReceivedMinutes));
        var start = Start(onlineStart); var finish = Finish(onlineFinish, finishReceivedMinutes);
        Assert.Equal(result, FastTrackTimeReconciler.EvaluateFacts(From, From.AddHours(1),
            new(start.TimeProvenance, start.VerifiedOriginalAt, start.ServerReceivedAt, start.ClaimedAt),
            new(finish.TimeProvenance, finish.VerifiedOriginalAt, finish.ServerReceivedAt, finish.ClaimedAt), true));
        Assert.Equal(pattern, result.EventPattern); Assert.Equal(status, result.Status);
        Assert.False(result.OriginalTimeVerified); Assert.Equal("NOT_VERIFIED", result.PhysicalExecutionTime);
        Assert.Equal(pattern != "ONLINE", result.TimingExceptionRequired);
    }

    [Theory]
    [InlineData("MISSING_START", "START_SOURCE_REQUIRED")]
    [InlineData("MISSING_FINISH", "FINISH_SOURCE_REQUIRED")]
    [InlineData("NO_AUTHORITY", "AUTHORITY_WINDOW_UNPROVEN")]
    [InlineData("EMPTY_WINDOW", "AUTHORITY_WINDOW_UNPROVEN")]
    [InlineData("LATE_START", "START_ADMISSION_OUTSIDE_WINDOW")]
    [InlineData("EXACT_EXPIRY_START", "START_ADMISSION_OUTSIDE_WINDOW")]
    [InlineData("EARLY_START", "START_ADMISSION_OUTSIDE_WINDOW")]
    [InlineData("CLAIM_FINISH_EXPIRED", "DECLARATION_OUTSIDE_WINDOW_OR_ORDER")]
    [InlineData("CLAIM_START_BEFORE_AUTHORITY", "DECLARATION_OUTSIDE_WINDOW_OR_ORDER")]
    [InlineData("FUTURE_CLAIM", "DECLARATION_OUTSIDE_WINDOW_OR_ORDER")]
    [InlineData("REVERSED_CLAIM", "DECLARATION_OUTSIDE_WINDOW_OR_ORDER")]
    [InlineData("REVERSED_RECEIPT", "SOURCE_CONTRADICTORY")]
    [InlineData("WRONG_START", "SOURCE_CONTRADICTORY")]
    [InlineData("FAKE_VERIFIED", "SOURCE_CONTRADICTORY")]
    [InlineData("METADATA_CONFLICT", "SOURCE_CONTRADICTORY")]
    public void MissingOrContradictorySourcesNeverTurnIntoAReviewCandidate(string fault, string status)
    {
        var start = Start(false); var finish = Finish(false, 30);
        if (fault is "LATE_START" or "EXACT_EXPIRY_START")
        {
            start = start with { ServerReceivedAt = From.AddMinutes(fault == "LATE_START" ? 61 : 60) };
            finish = finish with { ServerReceivedAt = From.AddHours(2) };
        }
        if (fault == "EARLY_START") start = start with { ServerReceivedAt = From.AddMinutes(-1) };
        if (fault == "CLAIM_FINISH_EXPIRED") finish = finish with { ClaimedAt = From.AddHours(1), ServerReceivedAt = From.AddHours(2) };
        if (fault == "CLAIM_START_BEFORE_AUTHORITY") start = start with { ClaimedAt = From.AddMinutes(-1) };
        if (fault == "FUTURE_CLAIM") finish = finish with { ClaimedAt = finish.ServerReceivedAt.AddSeconds(1) };
        if (fault == "REVERSED_CLAIM") finish = finish with { ClaimedAt = start.ClaimedAt.AddSeconds(-1) };
        if (fault == "REVERSED_RECEIPT") finish = finish with { ServerReceivedAt = start.ServerReceivedAt.AddSeconds(-1) };
        if (fault == "WRONG_START") finish = finish with { ExecutionStartId = Guid.NewGuid() };
        if (fault == "FAKE_VERIFIED") start = start with { VerifiedOriginalAt = start.ClaimedAt };
        var result = FastTrackTimeReconciler.Evaluate(fault == "NO_AUTHORITY" ? null : From,
            fault == "EMPTY_WINDOW" ? From : From.AddHours(1), fault == "MISSING_START" ? null : start, fault == "MISSING_FINISH" ? null : finish, fault == "METADATA_CONFLICT");
        Assert.Equal(status, result.Status); Assert.False(result.TimingExceptionRequired); Assert.False(result.OriginalTimeVerified);
    }

    [Fact]
    public void V2NeedsExplicitTimingExceptionAndV1SerializationStaysByteCompatible()
    {
        var v1 = new FastTrackOfflineAcceptance(FastTrackOfflineAcceptance.Policy, true, true, true, true);
        var wire = JsonSerializer.Serialize(v1, Json);
        Assert.DoesNotContain("timingException", wire);
        Assert.Equal("{\"basis\":\"FT_SIGNED_EVIDENCE_REVIEW_V1\",\"evidenceReviewed\":true,\"originalTimeUnverifiedAcknowledged\":true,\"afterEvidenceConfirmed\":true,\"authorizationWindowReviewed\":true}", wire);
        Assert.True(v1.IsValid("ACCEPT", "Reviewed retained sources"));
        Assert.False((v1 with { TimingExceptionAcknowledged = true }).IsValid("ACCEPT", "Reviewed retained sources"));
        var v2 = v1 with { Basis = FastTrackOfflineAcceptance.ReconciledPolicy };
        Assert.False(v2.IsValid("ACCEPT", "Reviewed retained sources"));
        Assert.False((v2 with { TimingExceptionAcknowledged = false }).IsValid("ACCEPT", "Reviewed retained sources"));
        Assert.True((v2 with { TimingExceptionAcknowledged = true }).IsValid("ACCEPT", "Reviewed retained sources"));
        Assert.False((v2 with { TimingExceptionAcknowledged = true }).IsValid("SUPPLEMENT", "Reviewed retained sources"));
    }

    private static RepairExecutionStart Start(bool online) => new(StartId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new('a', 64), From.AddMinutes(5), From.AddMinutes(10),
        online ? From.AddMinutes(10) : null, online ? RepairTimeProvenance.VerifiedOnline : RepairTimeProvenance.Uncertain,
        new('b', 64), "v1", "{}", Guid.NewGuid());
    private static RepairExecutionFinish Finish(bool online, int received) => new(Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(),
        StartId, Guid.NewGuid(), Guid.NewGuid(), Guid.NewGuid(), new('c', 64), From.AddMinutes(20), From.AddMinutes(received),
        online ? From.AddMinutes(received) : null, online ? RepairTimeProvenance.VerifiedOnline : RepairTimeProvenance.Uncertain, "{}");
}
