using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Messaging;

namespace RoadGuardSystem.ApiTests.Surveys;

internal static class SurveyGpsTestEvidence
{
    // These HTTP fixtures store synthetic upload records. No worker validates their bytes.
    internal static async Task MarkPassedAsync(AuthenticationSqlServerFixture sql, Guid dataset)
    {
        await using var db = sql.CreateDbContext();
        var source = await db.SurveyDataVersions.Where(row => row.Id == dataset)
            .Select(row => row.SourceManifest).SingleAsync();
        using var manifest = JsonDocument.Parse(source);
        foreach (var entry in manifest.RootElement.EnumerateArray().Where(entry => entry.GetProperty("purpose").GetString() == "SURVEY_VIDEO"))
        {
            var payload = JsonSerializer.Serialize(new
            {
                videoFileId = entry.GetProperty("fileId").GetGuid(),
                attempt = 1,
                status = "PASSED",
                sourceSha256 = entry.GetProperty("checksumSha256").GetString()
            });
            db.OutboxMessages.Add(OutboxMessage.Create(Guid.NewGuid(), "ai.real.video_gps_check_recorded.v1",
                DateTimeOffset.UtcNow, dataset, payload));
        }
        await db.SaveChangesAsync();
    }
}
