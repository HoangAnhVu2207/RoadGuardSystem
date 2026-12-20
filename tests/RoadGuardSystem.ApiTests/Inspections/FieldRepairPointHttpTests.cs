using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.TestFixtures;
using Xunit;

namespace RoadGuardSystem.ApiTests.Inspections;

[Collection(AuthenticationApiFixture.Name)]
public sealed class FieldRepairPointHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task SourcePublicationIsSeparateFromRepairAdmissionAndCannotFakeSourceConfirmation()
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = await Client(factory, source.Crew);
        using var pm = await Client(factory, source.Pm);
        var parentVersion = await db.FieldInspectionTasks.Where(x => x.Id == prepared.First.TaskId).Select(x => x.RowVersion).SingleAsync();
        var id = Guid.NewGuid();
        using var created = await Post(client, $"/api/v1/projects/{source.Project}/field-inspection-tasks/{prepared.First.TaskId}/repair-points",
            new { clientObservationId = id, assignmentId = prepared.First.AssignmentId }, Guid.NewGuid().ToString(), parentVersion);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var point = await created.Content.ReadFromJsonAsync<JsonElement>();
        var sourceVersion = Convert.FromBase64String(point.GetProperty("sourceVersion").GetString()!);
        var type = await db.Defects.Where(x => x.Id == source.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        var body = new
        {
            originId = Guid.NewGuid(),
            description = "Owned synthetic newly discovered point",
            defectTypeCode = type,
            severity = 1,
            observedAt = DateTimeOffset.UtcNow
        };
        var path = $"/api/v1/projects/{source.Project}/field-repair-points/{id}/source-submissions";
        var tasks = await db.FieldInspectionTasks.CountAsync(); var defects = await db.Defects.CountAsync();
        var key = Guid.NewGuid().ToString();
        using var submitted = await Post(client, path, body, key, sourceVersion);
        Assert.Equal(HttpStatusCode.Created, submitted.StatusCode);
        Assert.NotNull(submitted.Headers.Location);
        var publication = await submitted.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("PENDING_PM", publication.GetProperty("state").GetString());
        Assert.Equal(JsonValueKind.Null, publication.GetProperty("defectId").ValueKind);
        Assert.Equal(JsonValueKind.Null, publication.GetProperty("repair").ValueKind);
        Assert.NotEmpty(publication.GetProperty("reasonCodes").EnumerateArray());
        using var replay = await Post(client, path, body, key, sourceVersion);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal(publication.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        using var pmRead = await pm.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, pmRead.StatusCode);
        Assert.NotEqual(created.Headers.ETag, pmRead.Headers.ETag);
        var current = await pmRead.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("RECORDED", current.GetProperty("state").GetString());
        Assert.Equal("PENDING_PM", current.GetProperty("sourceState").GetString());
        using var decision = await Post(pm, $"/api/v1/projects/{source.Project}/field-observations/{id}/decisions",
            new { originId = Guid.NewGuid(), decision = "KEEP_NEW", reason = "No invented photo verification" },
            Guid.NewGuid().ToString(), Convert.FromBase64String(current.GetProperty("sourceVersion").GetString()!));
        Assert.Equal(HttpStatusCode.Conflict, decision.StatusCode);
        Assert.Equal("field_observation_before_photo_required", (await decision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var supplement = await Post(pm, $"/api/v1/projects/{source.Project}/field-observations/{id}/decisions",
            new { originId = Guid.NewGuid(), decision = "REQUEST_SUPPLEMENT", reason = "Provide missing source evidence" },
            Guid.NewGuid().ToString(), Convert.FromBase64String(current.GetProperty("sourceVersion").GetString()!));
        Assert.Equal(HttpStatusCode.Created, supplement.StatusCode);
        using var afterDecision = await client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, afterDecision.StatusCode);
        Assert.NotEqual(pmRead.Headers.ETag, afterDecision.Headers.ETag);
        Assert.Equal("SUPPLEMENT_REQUIRED", (await afterDecision.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("sourceState").GetString());
        Assert.Equal(tasks, await db.FieldInspectionTasks.CountAsync()); Assert.Equal(defects, await db.Defects.CountAsync());
        Assert.Equal(2, await db.Set<FieldDiscoveryEntry>().CountAsync(x => x.ObservationId == id));
        var eventIds = await db.Set<FieldDiscoveryEntry>().Where(x => x.ObservationId == id).Select(x => x.Id).ToArrayAsync();
        Assert.Equal(1, await db.OutboxMessages.CountAsync(x => eventIds.Contains(x.Id) && x.MessageType == "field.observation.submitted.v1"));
    }

    [Fact]
    public async Task RecordsTwoPointsWithoutChildTasksAndReplaysOneDurableResource()
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = await Client(factory, source.Crew);
        var taskCount = await db.FieldInspectionTasks.CountAsync();
        var assignmentCount = await db.FieldInspectionAssignments.CountAsync();
        var beforeDefects = await db.Defects.CountAsync();
        var version = await db.FieldInspectionTasks.Where(x => x.Id == prepared.First.TaskId).Select(x => x.RowVersion).SingleAsync();
        var id = Guid.NewGuid(); var key = Guid.NewGuid().ToString();
        var path = $"/api/v1/projects/{source.Project}/field-inspection-tasks/{prepared.First.TaskId}/repair-points";
        var body = new { clientObservationId = id, assignmentId = prepared.First.AssignmentId };
        using var created = await Post(client, path, body, key, version);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var resource = await created.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(id, resource.GetProperty("id").GetGuid());
        Assert.Equal("RECORDED", resource.GetProperty("state").GetString());
        Assert.Equal("DRAFT", resource.GetProperty("sourceState").GetString());
        Assert.Equal(2, resource.GetProperty("flowVersion").GetInt32());
        Assert.Equal(JsonValueKind.Null, resource.GetProperty("defectId").ValueKind);
        Assert.NotNull(created.Headers.ETag); Assert.False(created.Headers.ETag!.IsWeak);
        using var replay = await Post(client, path, body, key, version);
        Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
        Assert.Equal("true", Assert.Single(replay.Headers.GetValues("Idempotency-Replayed")));
        Assert.Equal(resource.GetRawText(), (await replay.Content.ReadFromJsonAsync<JsonElement>()).GetRawText());
        using var sameOrigin = await Post(client, path, body, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Created, sameOrigin.StatusCode);
        using var conflict = await Post(client, path, new { clientObservationId = Guid.NewGuid(), body.assignmentId }, key, version);
        Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        using var second = await Post(client, path, new { clientObservationId = Guid.NewGuid(), body.assignmentId }, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        using var read = await client.GetAsync(created.Headers.Location);
        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(created.Headers.ETag, read.Headers.ETag);
        var page = await client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{source.Project}/field-repair-points?parentTaskId={prepared.First.TaskId}&limit=1");
        Assert.Single(page.GetProperty("items").EnumerateArray());
        var cursor = page.GetProperty("nextCursor").GetString(); Assert.False(string.IsNullOrWhiteSpace(cursor));
        var next = await client.GetFromJsonAsync<JsonElement>($"/api/v1/projects/{source.Project}/field-repair-points?parentTaskId={prepared.First.TaskId}&limit=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Single(next.GetProperty("items").EnumerateArray());
        Assert.NotEqual(page.GetProperty("items")[0].GetProperty("id").GetGuid(), next.GetProperty("items")[0].GetProperty("id").GetGuid());
        Assert.Equal(JsonValueKind.Null, next.GetProperty("nextCursor").ValueKind);
        using var changedFilter = await client.GetAsync($"/api/v1/projects/{source.Project}/field-repair-points?limit=1&cursor={Uri.EscapeDataString(cursor!)}");
        Assert.Equal(HttpStatusCode.BadRequest, changedFilter.StatusCode);
        using var malformedCursor = await client.GetAsync($"/api/v1/projects/{source.Project}/field-repair-points?cursor=not-a-protected-cursor");
        Assert.Equal(HttpStatusCode.BadRequest, malformedCursor.StatusCode);
        Assert.Equal(taskCount, await db.FieldInspectionTasks.CountAsync());
        Assert.Equal(assignmentCount, await db.FieldInspectionAssignments.CountAsync());
        Assert.Equal(beforeDefects, await db.Defects.CountAsync());
        Assert.Equal(2, await db.Set<FieldRepairPoint>().CountAsync(x => x.ParentTaskId == prepared.First.TaskId));
        using var pm = await Client(factory, source.Pm);
        Assert.Equal(HttpStatusCode.NotFound, (await pm.GetAsync(created.Headers.Location)).StatusCode);
    }

    [Fact]
    public async Task CookieRequiresCsrfAndStrongParentVersionAndChecksCurrentAssignment()
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        var user = await db.Users.AsNoTracking().SingleAsync(x => x.Id == source.Crew);
        using var client = await WebCookieTestClient.Login(factory, user.Email!);
        var path = $"/api/v1/projects/{source.Project}/field-inspection-tasks/{prepared.First.TaskId}/repair-points";
        var body = new { clientObservationId = Guid.NewGuid(), assignmentId = prepared.First.AssignmentId };
        var version = await db.FieldInspectionTasks.Where(x => x.Id == prepared.First.TaskId).Select(x => x.RowVersion).SingleAsync();
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var noCsrf = await Post(client, path, body, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Forbidden, noCsrf.StatusCode);
        await WebCookieTestClient.RefreshCsrf(client);
        using var missing = await Post(client, path, body, Guid.NewGuid().ToString(), null);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        using var weakRequest = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        weakRequest.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        weakRequest.Headers.TryAddWithoutValidation("If-Match", "W/\"" + Convert.ToBase64String(version) + "\"");
        Assert.Equal(HttpStatusCode.BadRequest, (await client.SendAsync(weakRequest)).StatusCode);
        using var stale = await Post(client, path, body, Guid.NewGuid().ToString(), new byte[8]);
        Assert.Equal(HttpStatusCode.Conflict, stale.StatusCode);
        Assert.Equal("concurrency_conflict", (await stale.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        using var wrong = await Post(client, path, new { body.clientObservationId, assignmentId = Guid.NewGuid() }, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Forbidden, wrong.StatusCode);
        using var pm = await Client(factory, source.Pm);
        Assert.Equal(HttpStatusCode.Forbidden, (await Post(pm, path, body, Guid.NewGuid().ToString(), version)).StatusCode);
        using var created = await Post(client, path, body, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        using var otherProject = await client.GetAsync($"/api/v1/projects/{Guid.NewGuid()}/field-repair-points/{body.clientObservationId}");
        Assert.Equal(HttpStatusCode.Forbidden, otherProject.StatusCode);
    }

    [Fact]
    public async Task PointCannotUseLegacySubmitToCreateChildRepairOrDefect()
    {
        await using var db = sql.CreateDbContext();
        var source = await GenuineProtectedSource.Seed(db, sql);
        var prepared = await ND01OriginalWindowFixture.Prepare(db,
            new(source.Pm, source.Crew, source.Supervisor, source.Project, source.Road, source.Route, source.Set, source.Defect));
        using var keys = prepared.Keys;
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = await Client(factory, source.Crew);
        var version = await db.FieldInspectionTasks.Where(x => x.Id == prepared.First.TaskId).Select(x => x.RowVersion).SingleAsync();
        var id = Guid.NewGuid();
        using var created = await Post(client, $"/api/v1/projects/{source.Project}/field-inspection-tasks/{prepared.First.TaskId}/repair-points",
            new { clientObservationId = id, assignmentId = prepared.First.AssignmentId }, Guid.NewGuid().ToString(), version);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var sourceVersion = await db.Set<FieldDiscovery>().Where(x => x.Id == id).Select(x => x.RowVersion).SingleAsync();
        var tasks = await db.FieldInspectionTasks.CountAsync(); var defects = await db.Defects.CountAsync();
        var type = await db.Defects.Where(x => x.Id == source.Defect).Select(x => x.DefectTypeCode).SingleAsync();
        using var submit = await Post(client, $"/api/v1/projects/{source.Project}/field-observations/{id}/submissions", new
        {
            originId = Guid.NewGuid(),
            description = "synthetic point source",
            defectTypeCode = type,
            severity = 1,
            observedAt = DateTimeOffset.UtcNow
        }, Guid.NewGuid().ToString(), sourceVersion);
        Assert.Equal(HttpStatusCode.Conflict, submit.StatusCode);
        Assert.Equal("field_point_requires_point_workflow", (await submit.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
        Assert.Equal(tasks, await db.FieldInspectionTasks.CountAsync()); Assert.Equal(defects, await db.Defects.CountAsync());
        Assert.False(await db.Set<FieldDiscoveryEntry>().AnyAsync(x => x.ObservationId == id));
    }

    private async Task<HttpClient> Client(AuthenticationWebApplicationFactory factory, Guid actor)
    {
        await using var db = sql.CreateDbContext();
        var user = await db.Users.AsNoTracking().SingleAsync(x => x.Id == actor);
        var client = factory.CreateClient(new() { BaseAddress = new("https://localhost") });
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = user.Email, password = "Current1!" });
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        return client;
    }
    private static Task<HttpResponseMessage> Post(HttpClient client, string path, object body, string key, byte[]? version)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = JsonContent.Create(body) };
        request.Headers.Add("Idempotency-Key", key);
        if (version is not null) request.Headers.IfMatch.Add(new EntityTagHeaderValue("\"" + Convert.ToBase64String(version) + "\""));
        return client.SendAsync(request);
    }
}
