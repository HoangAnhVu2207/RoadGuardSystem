using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.BusinessObjects.Messaging;
using RoadGuardSystem.Repositories.Processing;

namespace RoadGuardSystem.Repositories.Implementations.Processing;

internal static class SurveyVideoGpsChecks
{
    internal const string IntentType = "ai.real.dataset_submitted.v1";
    internal const string RecheckIntentType = "ai.real.video_recheck_requested.v1";
    private const string ResultType = "ai.real.video_gps_check_recorded.v1";
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    internal sealed record Check(Guid VideoFileId, int Attempt, string Status, string? ReasonCode,
        string SourceSha256, AiVideoGpsProof? Proof = null, DateTimeOffset? RetryAt = null, int Failures = 0);

    internal static async Task<Dictionary<Guid, Check>> ReadAsync(RoadGuardDbContext db, Guid datasetId, CancellationToken ct)
    {
        var payloads = await db.OutboxMessages.AsNoTracking()
            .Where(x => x.CorrelationId == datasetId && x.MessageType == ResultType)
            .Select(x => x.PayloadJson).ToArrayAsync(ct);
        return payloads.Select(x => JsonSerializer.Deserialize<Check>(x, JsonOptions)
                ?? throw new InvalidOperationException("Invalid survey GPS record."))
            .GroupBy(x => x.VideoFileId).ToDictionary(g => g.Key, g => g.MaxBy(x => x.Attempt)!);
    }

    internal static bool RequiresCheck(IEnumerable<string> intents) => intents.Any(x =>
    {
        using var payload = JsonDocument.Parse(x);
        return payload.RootElement.ValueKind == JsonValueKind.Object &&
            payload.RootElement.TryGetProperty("gpsGateRequired", out var required) && required.ValueKind == JsonValueKind.True;
    });

    internal static Task<string[]> ReadIntentsAsync(RoadGuardDbContext db, Guid datasetId, CancellationToken ct) =>
        db.OutboxMessages.AsNoTracking().Where(x => x.CorrelationId == datasetId && x.MessageType == IntentType)
            .Select(x => x.PayloadJson).ToArrayAsync(ct);

    internal static async Task<(string? BlockCode, bool Verified)> ReadReviewAsync(RoadGuardDbContext db, Guid datasetId,
        string sourceManifest, CancellationToken ct)
    {
        var required = RequiresCheck(await ReadIntentsAsync(db, datasetId, ct));
        var checks = await ReadAsync(db, datasetId, ct);
        var videos = AiVideoWorkRepository.VideoIds(sourceManifest);
        var statuses = videos
            .Where(id => required || checks.ContainsKey(id))
            .Select(id => checks.GetValueOrDefault(id)?.Status).ToArray();
        if (statuses.Contains("SUPPLEMENT_REQUIRED")) return ("survey_gps_supplement_required", false);
        if (statuses.Any(status => status != "PASSED")) return ("survey_gps_not_ready", false);
        return (null, videos.Length > 0 && statuses.Length == videos.Length);
    }

    private sealed record Recheck(Guid VideoFileId);

    internal static string RecheckPayload(Guid fileId) => JsonSerializer.Serialize(new Recheck(fileId), JsonOptions);

    internal static Guid RecheckVideoId(string payload) => JsonSerializer.Deserialize<Recheck>(payload, JsonOptions)!.VideoFileId;

    internal static void Record(RoadGuardDbContext db, Guid datasetId, DateTimeOffset now, Check check) =>
        db.OutboxMessages.Add(OutboxMessage.Create(Guid.NewGuid(), ResultType, now, datasetId,
            JsonSerializer.Serialize(check, JsonOptions)));

    internal static Task LockDatasetAsync(RoadGuardDbContext db, Guid datasetId, CancellationToken ct)
    {
        var resource = "ai-video-dataset:" + datasetId.ToString("D");
        return db.Database.ExecuteSqlInterpolatedAsync($"DECLARE @r int; EXEC @r = sp_getapplock @Resource={resource}, @LockMode='Exclusive', @LockOwner='Transaction', @LockTimeout=10000; IF @r < 0 THROW 51000, 'AI_DATASET_LOCK_UNAVAILABLE', 1;", ct);
    }
}
