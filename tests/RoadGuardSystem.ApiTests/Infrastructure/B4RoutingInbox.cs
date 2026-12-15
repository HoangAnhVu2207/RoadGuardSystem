using System.Net.Http.Json;
using System.Text.Json;
using Xunit;

namespace RoadGuardSystem.ApiTests.Infrastructure;

internal static class B4RoutingInbox
{
    internal static async Task<List<JsonElement>> ReadAllAsync(HttpClient supervisor)
    {
        var rows = new List<JsonElement>();
        var cursors = new HashSet<string>(StringComparer.Ordinal);
        string? cursor = null;
        do
        {
            var path = "/api/v1/routing-inbox?limit=50" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor));
            var page = await supervisor.GetFromJsonAsync<JsonElement>(path);
            rows.AddRange(page.GetProperty("items").EnumerateArray());
            cursor = page.GetProperty("nextCursor").GetString();
            Assert.True(cursor is null || cursors.Add(cursor), "Repeated routing inbox cursor.");
        } while (cursor is not null);
        Assert.Equal(rows.Count, rows.Select(i => (i.GetProperty("caseId").GetGuid(), i.GetProperty("reportId").GetGuid())).Distinct().Count());
        return rows;
    }
}
