using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.ApiTests.Infrastructure;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

public sealed class FieldWebReadHttpTests(AuthenticationSqlServerFixture sql) : IClassFixture<AuthenticationSqlServerFixture>
{
    [Fact]
    public async Task PersistedCodesCurrentStatusesAndFilteredPagesMatchCrewWithoutChangingReceipts()
    {
        await using var db = sql.CreateDbContext(); var source = await GenuineProtectedSource.Seed(db, sql);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var pm = await WebCookieTestClient.Login(factory, await db.Users.Where(x => x.Id == source.Pm).Select(x => x.Email!).SingleAsync());
        using var crew = await WebCookieTestClient.Login(factory, await db.Users.Where(x => x.Id == source.Crew).Select(x => x.Email!).SingleAsync());
        using var sup = await WebCookieTestClient.Login(factory, await db.Users.Where(x => x.Id == source.Supervisor).Select(x => x.Email!).SingleAsync());
        var root = $"/api/v1/projects/{source.Project}/field-inspection-tasks";
        var version = Convert.ToBase64String(await db.Defects.Where(x => x.Id == source.Defect).Select(x => EF.Property<byte[]>(x, "RowVersion")).SingleAsync());
        var ids = new List<Guid>();
        for (var index = 0; index < 5; index++)
        {
            var input = new
            {
                defectId = source.Defect,
                defectVersion = version,
                sourceKind = "REPORTER",
                routeVersionId = source.Route,
                segmentSetId = source.Set,
                purpose = "PRE_MEASUREMENT",
                requiredMeasurementType = 4,
                measurementScope = "{}",
                assignedToUserId = source.Crew,
                dueAt = DateTimeOffset.UtcNow.AddDays(1)
            };
            var key = Guid.NewGuid().ToString();
            var created = await Post(pm, root, input, key);
            var body = await Body(created, 201); var id = body.GetProperty("id").GetGuid(); ids.Add(id);
            Assert.False(body.TryGetProperty("taskCode", out _)); // Receipt wire is unchanged.
            Assert.Equal(body.GetRawText(), (await Body(await Post(pm, root, input, key), 200)).GetRawText());
        }
        async Task Action(HttpClient client, Guid id, string action)
        {
            using var detail = await client.GetAsync(root + "/" + id);
            await Body(await Post(client, root + "/" + id + "/" + action, new { reason = "HTTP lifecycle test" }, version: detail.Headers.ETag!.Tag), 201);
        }
        await Action(crew, ids[0], "accept");
        await Action(pm, ids[1], "cancel");
        Assert.Equal("Cancelled", (await Body(await pm.GetAsync(root + "/" + ids[1]))).GetProperty("status").GetString());
        await Action(crew, ids[2], "reject");
        Assert.Equal("Rejected", (await Body(await pm.GetAsync(root + "/" + ids[2]))).GetProperty("status").GetString());
        using (var rejected = await pm.GetAsync(root + "/" + ids[2]))
            await Body(await Post(pm, root + "/" + ids[2] + "/reassign", new { reason = "Reassign rejected task", assignedToUserId = source.Crew }, version: rejected.Headers.ETag!.Tag), 201);

        var web = await Body(await pm.GetAsync(root));
        var mobile = await Body(await crew.GetAsync("/api/v1/me/inspection-tasks"));
        foreach (var id in ids)
        {
            var detail = await Body(await pm.GetAsync(root + "/" + id));
            var list = web.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
            Assert.Equal(detail.GetProperty("taskCode").GetString(), list.GetProperty("taskCode").GetString());
            var stored = await db.FieldInspectionTasks.AsNoTracking().Where(x => x.Id == id).Select(x => x.TaskCode).SingleAsync();
            Assert.Equal(stored, detail.GetProperty("taskCode").GetString());
            if (id != ids[1])
            {
                var m = mobile.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == id);
                Assert.Equal(stored, m.GetProperty("taskCode").GetString());
                Assert.Equal(detail.GetProperty("status").GetString()!.ToUpperInvariant(), m.GetProperty("status").GetString());
            }
        }
        var history = await Body(await crew.GetAsync("/api/v1/me/inspection-tasks?acceptance=REJECTED"));
        var oldAssignment = history.GetProperty("items").EnumerateArray().Single(x => x.GetProperty("id").GetGuid() == ids[2]);
        Assert.True(oldAssignment.GetProperty("isHistory").GetBoolean());
        Assert.Equal(JsonValueKind.Null, oldAssignment.GetProperty("status").ValueKind);
        Assert.Equal("REJECTED", oldAssignment.GetProperty("acceptanceOutcome").GetString());
        Assert.Equal("NewAssigned", (await Body(await pm.GetAsync(root + "/" + ids[2]))).GetProperty("status").GetString());
        var accepted = await Body(await pm.GetAsync(root + "?status= accepted "));
        Assert.Equal(ids[0], Assert.Single(accepted.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var code = (await Body(await pm.GetAsync(root + "/" + ids[3]))).GetProperty("taskCode").GetString()!;
        var exact = await Body(await sup.GetAsync(root + "?status=newassigned&search=" + Uri.EscapeDataString("  " + code.ToLowerInvariant() + "  ")));
        Assert.Equal(ids[3], Assert.Single(exact.GetProperty("items").EnumerateArray()).GetProperty("id").GetGuid());
        var all = new List<Guid>(); string? after = null;
        do
        {
            var page = await Body(await pm.GetAsync(root + "?status=NewAssigned&search=field-&limit=1" + (after is null ? "" : "&afterId=" + after)));
            all.AddRange(page.GetProperty("items").EnumerateArray().Select(x => { Assert.Equal("NewAssigned", x.GetProperty("status").GetString()); return x.GetProperty("id").GetGuid(); }));
            after = page.GetProperty("nextCursor").GetString();
        } while (after is not null);
        Assert.Equal(3, all.Count); Assert.Equal(all.Count, all.Distinct().Count());
        foreach (var query in new[] { "status=bad", "status=%20", "status=1", "status=Accepted,Cancelled", "limit=0", "limit=101", "afterId=bad", "afterId=" + Guid.Empty, "search=" + new string('x', 81) })
            Assert.Equal(HttpStatusCode.BadRequest, (await pm.GetAsync(root + "?" + query)).StatusCode);
        Assert.Empty((await Body(await pm.GetAsync(root + "?search=does-not-exist"))).GetProperty("items").EnumerateArray());
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync(root.Replace(source.Project.ToString(), Guid.NewGuid().ToString(), StringComparison.Ordinal))).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await pm.GetAsync("/api/v1/me/inspection-tasks")).StatusCode);
        Assert.Empty((await Body(await pm.GetAsync(root + "?search=%25"))).GetProperty("items").EnumerateArray());
        // Isolated legacy-shape fixture: SQL permits an empty non-null stored code; GET must not fabricate it.
        await db.FieldInspectionTasks.Where(x => x.Id == ids[4]).ExecuteUpdateAsync(x => x.SetProperty(t => t.TaskCode, ""));
        Assert.Equal("", (await Body(await pm.GetAsync(root + "/" + ids[4]))).GetProperty("taskCode").GetString());
        if (Environment.GetEnvironmentVariable("RG_FIELD_READ_EVIDENCE") is { } directory)
        { Directory.CreateDirectory(directory); await File.WriteAllTextAsync(Path.Combine(directory, "field-list.json"), exact.GetRawText()); }
    }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object input, string? key = null, string? version = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(input) };
        request.Headers.Add("Idempotency-Key", key ?? Guid.NewGuid().ToString()); if (version is not null) request.Headers.Add("If-Match", version);
        return client.SendAsync(request);
    }
    private static async Task<JsonElement> Body(HttpResponseMessage response, int status = 200)
    {
        var raw = await response.Content.ReadAsStringAsync(); Assert.True((int)response.StatusCode == status, $"Expected {status}, got {(int)response.StatusCode}: {raw}");
        return JsonDocument.Parse(raw).RootElement.Clone();
    }
}
