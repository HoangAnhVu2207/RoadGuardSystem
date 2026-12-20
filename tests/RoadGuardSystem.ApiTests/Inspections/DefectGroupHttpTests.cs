using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Inspections;
using Xunit;
namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(DefectGroupApiFixture.Name)]
public sealed partial class DefectGroupHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task GroupAndBatchUseRealFieldAdmissionAndDurableReplay()
    {
        var pm = await sql.CreateUserAsync($"group-pm-{Guid.NewGuid():N}", "Current1!", UserRoleCode.ProjectManager);
        var crew = await sql.CreateUserAsync($"group-crew-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var other = await sql.CreateUserAsync($"group-other-{Guid.NewGuid():N}", "Current1!", UserRoleCode.RepairCrew);
        var reporter = await sql.CreateUserAsync($"group-source-{Guid.NewGuid():N}", "Current1!", UserRoleCode.Reporter);
        var scope = await H3FieldInspectionWorkflowHttpTests.Seed(sql, pm.Id, crew.Id, other.Id, reporter.Id);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
            services.AddScoped(provider => new RoadGuardSystem.Services.Implementations.Inspections.DefectGroupService(
                provider.GetRequiredService<RoadGuardSystem.Repositories.Inspections.IDefectGroupRepository>(),
                provider.GetRequiredService<RoadGuardSystem.Services.Authorization.IProjectScopeGuard>(),
                new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
                { ["Features:DefectGroupsEnabled"] = "true" }).Build())));
        using var client = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(pm.UserName!));
        var root = $"/api/v1/projects/{scope.Project}/defect-groups";
        var body = new { displayName = "Independent group", defects = new[] { new { defectId = scope.Defect, defectVersion = scope.Version } } };
        using var missing = await client.PostAsJsonAsync(root, body);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        var key = Guid.NewGuid().ToString();
        using var created = await Post(client, root, body, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var group = (await created.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid();
        var etag = created.Headers.ETag!.Tag;
        using var replay = await Post(client, root, body, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode);
        Assert.Equal(group, (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        var concurrentKey = Guid.NewGuid().ToString();
        var concurrent = await Task.WhenAll(Post(client, root, body, concurrentKey), Post(client, root, body, concurrentKey));
        Assert.Contains(concurrent, x => x.StatusCode == HttpStatusCode.Created);
        Assert.All(concurrent, x => Assert.True(x.StatusCode is HttpStatusCode.Created or HttpStatusCode.OK));
        var concurrentIds = new List<Guid>();
        foreach (var response in concurrent)
        {
            concurrentIds.Add((await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
            response.Dispose();
        }
        Assert.Single(concurrentIds.Distinct());
        using var conflict = await Post(client, root, new { displayName = "Changed", body.defects }, key);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        var batchInput = new
        {
            assignedToUserId = crew.Id,
            dueAt = DateTimeOffset.UtcNow.AddDays(1),
            items = new[] { new {
            defectId = scope.Defect, defectVersion = scope.Version, sourceKind = "REPORTER", routeVersionId = scope.Route,
            segmentSetId = scope.Set, purpose = "PRE_MEASUREMENT", requiredMeasurementType = 4, measurementScope = "{}" } }
        };
        var dispatch = root + $"/{group}/measurement-batches";
        using var preview = await Post(client, dispatch + "/preview", batchInput, null, etag);
        Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
        Assert.True((await preview.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("items")[0].GetProperty("eligible").GetBoolean());
        await using (var db = sql.CreateDbContext()) Assert.False(await db.FieldInspectionTasks.AnyAsync(x => x.ProjectId == scope.Project));
        var badInput = System.Text.Json.Nodes.JsonNode.Parse(JsonSerializer.Serialize(batchInput))!;
        var badPoint = badInput["items"]![0]!.DeepClone();
        badPoint["defectId"] = Guid.NewGuid();
        badInput["items"]!.AsArray().Add(badPoint);
        using var rejected = await Post(client, dispatch, badInput, Guid.NewGuid().ToString(), etag);
        Assert.Equal(HttpStatusCode.Conflict, rejected.StatusCode);
        await using (var emptyDb = sql.CreateDbContext())
        {
            Assert.False(await emptyDb.Set<MeasurementBatch>().AnyAsync(x => x.ProjectId == scope.Project));
            Assert.False(await emptyDb.FieldInspectionTasks.AnyAsync(x => x.ProjectId == scope.Project));
        }
        var dispatchKey = Guid.NewGuid().ToString();
        using var batch = await Post(client, dispatch, batchInput, dispatchKey, etag);
        Assert.Equal(HttpStatusCode.Created, batch.StatusCode);
        var view = await batch.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Single(view.GetProperty("items").EnumerateArray());
        Assert.Equal(0, view.GetProperty("progress").GetProperty("completedCount").GetInt32());
        using var batchReplay = await Post(client, dispatch, batchInput, dispatchKey, etag);
        Assert.Equal(HttpStatusCode.OK, batchReplay.StatusCode);
        Assert.Equal(view.GetProperty("id").GetGuid(), (await batchReplay.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetGuid());
        using var stale = await Post(client, dispatch, batchInput, Guid.NewGuid().ToString(), etag);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        var batchPath = $"/api/v1/projects/{scope.Project}/measurement-batches/{view.GetProperty("id").GetGuid()}";
        using var crewClient = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(crew.UserName!));
        Assert.Equal(HttpStatusCode.OK, (await crewClient.GetAsync(batchPath)).StatusCode);
        using var otherClient = await WebCookieTestClient.Login(factory, AuthenticationSqlServerFixture.EmailFor(other.UserName!));
        Assert.Equal(HttpStatusCode.Forbidden, (await otherClient.GetAsync(batchPath)).StatusCode);
        Assert.Empty((await otherClient.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{scope.Project}/measurement-batches")).GetProperty("items").EnumerateArray());
        crewClient.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.Forbidden, (await crewClient.PostAsJsonAsync(root, body)).StatusCode);
        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(1, await db.FieldInspectionTasks.CountAsync(x => x.ProjectId == scope.Project));
            Assert.Equal(1, await db.Set<MeasurementBatch>().CountAsync(x => x.ProjectId == scope.Project));
            await db.Database.ExecuteSqlInterpolatedAsync($"UPDATE ProjectMembers SET Status=2 WHERE ProjectId={scope.Project} AND UserId={pm.Id}");
        }
        using var revoked = await Post(client, root, body, key);
        Assert.Equal(HttpStatusCode.Forbidden, revoked.StatusCode);
    }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string? key, string? etag = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (etag is not null) request.Headers.Add("If-Match", etag);
        return client.SendAsync(request);
    }
}

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class DefectGroupApiFixture : ICollectionFixture<AuthenticationSqlServerFixture>
{
    public const string Name = "Defect group isolated SQL HTTP collection";
}
