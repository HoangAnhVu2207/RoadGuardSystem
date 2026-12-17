using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.DTOs.Devices;
using RoadGuardSystem.BusinessObjects.Devices;
using Xunit;

namespace RoadGuardSystem.ApiTests.Surveys;

[Collection(AuthenticationApiFixture.Name)]
public sealed class DroneRegistryHttpTests(AuthenticationSqlServerFixture sql)
{
    private const string Path = "/api/v1/drones";
    [Fact]
    public async Task SupervisorCookieWritesAreAuditedVersionedAtomicAndReplaysCheckCurrentAuthority()
    {
        var sup = await sql.CreateUserAsync("drone-sup-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
        var pm = await sql.CreateUserAsync("drone-pm-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.ProjectManager);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = await WebCookieTestClient.Login(factory, sup.Email!);
        using var other = await WebCookieTestClient.Login(factory, pm.Email!);
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(Path)).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await other.GetAsync(Path)).StatusCode);
        var input = new CreateDroneDto(" TEST-" + Guid.NewGuid().ToString("N") + " ", "Test model", "ACTIVE", "v1", "Register synthetic test device");
        var key = Guid.NewGuid().ToString("N");
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        await Error(await Write(client, HttpMethod.Post, Path, input, key), 403, "csrf_failed");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "wrong");
        await Error(await Write(client, HttpMethod.Post, Path, input, key), 403, "csrf_failed");
        await WebCookieTestClient.RefreshCsrf(client);
        await Error(await Write(client, HttpMethod.Post, Path, input, null), 428, "precondition_required");
        using var created = await Write(client, HttpMethod.Post, Path, input, key);
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var item = (await created.Content.ReadFromJsonAsync<DroneRegistryDto>())!;
        Assert.Equal(input.SerialNo.Trim(), item.SerialNo);
        Assert.Equal('"' + item.Version + '"', created.Headers.ETag!.Tag);
        using var replay = await Write(client, HttpMethod.Post, Path, input, key);
        Assert.Equal(HttpStatusCode.OK, replay.StatusCode); Assert.Equal(item, await replay.Content.ReadFromJsonAsync<DroneRegistryDto>());
        await Error(await Write(client, HttpMethod.Post, Path, input with { Model = "Changed" }, key), 409, "idempotency_key_reused");
        await Error(await Write(client, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")), 409, "drone_serial_conflict");
        var url = Path + "/" + item.Id;
        using var detail = await client.GetAsync(url); Assert.Equal(item, await detail.Content.ReadFromJsonAsync<DroneRegistryDto>());
        var update = new UpdateDroneDto("Kept model", "MAINTENANCE", "v2", "Maintenance inspection");
        await Error(await Write(client, HttpMethod.Patch, url, update, Guid.NewGuid().ToString("N")), 428, "precondition_required");
        await Error(await Write(client, HttpMethod.Patch, url, update, Guid.NewGuid().ToString("N"), "W/" + detail.Headers.ETag!.Tag), 400, "validation_error");
        var race = await Task.WhenAll(Write(client, HttpMethod.Patch, url, update, Guid.NewGuid().ToString("N"), detail.Headers.ETag.Tag), Write(client, HttpMethod.Patch, url, update, Guid.NewGuid().ToString("N"), detail.Headers.ETag.Tag));
        Assert.Single(race, x => x.StatusCode == HttpStatusCode.OK);
        await Error(Assert.Single(race, x => x.StatusCode == HttpStatusCode.Conflict), 409, "concurrency_conflict");
        var changed = (await client.GetFromJsonAsync<DroneRegistryDto>(url))!; Assert.Equal("MAINTENANCE", changed.Status); Assert.NotEqual(item.Version, changed.Version);
        var restore = new UpdateDroneDto(item.Model, item.Status, item.ChecklistVersion, "Restore to original metadata");
        var restoreKey = Guid.NewGuid().ToString("N");
        using var restored = await Write(client, HttpMethod.Patch, url, restore, restoreKey, '"' + changed.Version + '"'); Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
        var sameState = (await restored.Content.ReadFromJsonAsync<DroneRegistryDto>())!; Assert.NotEqual(item.Version, sameState.Version);
        using var restoreReplay = await Write(client, HttpMethod.Patch, url, restore, restoreKey, '"' + changed.Version + '"'); Assert.Equal(sameState, await restoreReplay.Content.ReadFromJsonAsync<DroneRegistryDto>());
        await using (var db = sql.CreateDbContext())
        {
            Assert.Equal(1, await db.DroneDevices.CountAsync(x => x.SerialNo == item.SerialNo));
            var audits = await db.AuditLogs.Where(x => x.EntityType == "DroneDevice" && x.EntityId == item.Id && x.Source == "drone.registry.v1").ToArrayAsync();
            Assert.Equal(3, audits.Length); Assert.All(audits, x => Assert.Equal(sup.Id, x.ActorUserId));
            Assert.Contains(audits, x => x.Reason == update.Reason);
            await db.Users.Where(x => x.Id == sup.Id).ExecuteUpdateAsync(x => x.SetProperty(u => u.Status, UserStatus.Suspended));
        }
        Assert.Equal(HttpStatusCode.Unauthorized, (await Write(client, HttpMethod.Post, Path, input, key)).StatusCode);
        using var bearer = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var auth = await bearer.PostAsJsonAsync("/api/v1/auth/login", new { email = pm.Email, password = "Current1!" });
        bearer.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await auth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        await Error(await Write(bearer, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")), 403, "access_forbidden");
    }

    [Fact]
    public async Task RegistryPaginationAndBearerSerialRacePreserveSharedDeviceStateLocks()
    {
        var sup = await sql.CreateUserAsync("drone-race-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
        using var client = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var auth = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = sup.Email, password = "Current1!" });
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", (await auth.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        var secondSupervisor = await sql.CreateUserAsync("drone-race-other-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
        using var secondClient = await WebCookieTestClient.Login(factory, secondSupervisor.Email!);
        var input = new CreateDroneDto("RACE-" + Guid.NewGuid().ToString("N"), "Model", "ACTIVE", null, "Test concurrent create");
        var race = await Task.WhenAll(Write(client, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")), Write(secondClient, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")));
        var winner = Assert.Single(race, x => x.StatusCode == HttpStatusCode.Created); await Error(Assert.Single(race, x => x.StatusCode == HttpStatusCode.Conflict), 409, "drone_serial_conflict");
        var item = (await winner.Content.ReadFromJsonAsync<DroneRegistryDto>())!;
        var sameKey = Guid.NewGuid().ToString("N");
        var sameInput = input with { SerialNo = "SAMEKEY-" + Guid.NewGuid().ToString("N") };
        var sameRace = await Task.WhenAll(Write(client, HttpMethod.Post, Path, sameInput, sameKey), Write(client, HttpMethod.Post, Path, sameInput, sameKey));
        Assert.Single(sameRace, x => x.StatusCode == HttpStatusCode.Created); Assert.Single(sameRace, x => x.StatusCode == HttpStatusCode.OK);
        Assert.Equal(await sameRace[0].Content.ReadFromJsonAsync<DroneRegistryDto>(), await sameRace[1].Content.ReadFromJsonAsync<DroneRegistryDto>());

        await Error(await client.GetAsync(Path + "?limit=0"), 400, "validation_error");
        await Error(await client.GetAsync(Path + "?limit=101"), 400, "validation_error");
        await Error(await client.GetAsync(Path + "?status=INACTIVE"), 400, "validation_error");
        await Error(await client.GetAsync(Path + "?status="), 400, "validation_error");
        await Error(await client.GetAsync(Path + "?cursor=invalid"), 400, "validation_error");
        await Error(await client.GetAsync(Path + "?projectId=" + Guid.NewGuid()), 400, "validation_error");
        await Error(await client.GetAsync(Path + "/" + Guid.NewGuid()), 404, "not_found");
        foreach (var sort in new[] { "serialNoAsc", "serialNoDesc", "modelAsc", "modelDesc" })
        {
            var found = await client.GetFromJsonAsync<DroneRegistryPageDto>($"{Path}?sort={sort}&search={item.SerialNo[5..]}&limit=1");
            Assert.Equal(item.Id, Assert.Single(found!.Items).Id);
        }
        var second = await Write(client, HttpMethod.Post, Path, input with { SerialNo = "OTHER-" + Guid.NewGuid().ToString("N"), Status = "RETIRED" }, Guid.NewGuid().ToString("N")); Assert.Equal(HttpStatusCode.Created, second.StatusCode);
        var ids = new List<Guid>(); string? cursor = null;
        do { var page = (await client.GetFromJsonAsync<DroneRegistryPageDto>(Path + "?limit=1" + (cursor is null ? "" : "&cursor=" + Uri.EscapeDataString(cursor))))!; ids.AddRange(page.Items.Select(x => x.Id)); cursor = page.NextCursor; } while (cursor is not null);
        Assert.Equal(ids.Count, ids.Distinct().Count()); Assert.Contains(item.Id, ids);
        foreach (var sort in new[] { "serialNoAsc", "serialNoDesc", "modelAsc", "modelDesc" })
        {
            var path = Path + "?limit=1&sort=" + sort;
            var head = await client.GetFromJsonAsync<DroneRegistryPageDto>(path);
            var next = Uri.EscapeDataString(head!.NextCursor!);
            var tail = await client.GetFromJsonAsync<DroneRegistryPageDto>(path + "&cursor=" + next);
            Assert.NotEqual(Assert.Single(head.Items).Id, Assert.Single(tail!.Items).Id);
            await Error(await client.GetAsync(path + "&cursor=" + next + "&search=changed"), 400, "validation_error");
        }
        var active = (await client.GetFromJsonAsync<DroneRegistryPageDto>(Path + "?status=ACTIVE&limit=1"))!;
        Assert.All(active.Items, x => Assert.Equal("ACTIVE", x.Status));
        if (active.NextCursor is not null) await Error(await client.GetAsync(Path + "?status=RETIRED&cursor=" + Uri.EscapeDataString(active.NextCursor)), 400, "validation_error");
        // Shared device read lock used by submit is held to transaction end; a status write waits.
        await using var db = sql.CreateDbContext();
        await using var tx = await db.Database.BeginTransactionAsync();
        Assert.Equal(DroneDeviceStatus.Active, (await db.DroneDevices.FromSqlInterpolated($"SELECT * FROM [DroneDevices] WITH (HOLDLOCK) WHERE [Id]={item.Id}").AsNoTracking().SingleAsync()).Status);
        var blocked = Write(client, HttpMethod.Patch, Path + "/" + item.Id, new UpdateDroneDto(null, "MAINTENANCE", null, "Concurrent status change"), Guid.NewGuid().ToString("N"), winner.Headers.ETag!.Tag);
        await Task.Delay(200); Assert.False(blocked.IsCompleted);
        await tx.CommitAsync(); Assert.Equal(HttpStatusCode.OK, (await blocked).StatusCode);
        Assert.Equal(DroneDeviceStatus.Maintenance, (await db.DroneDevices.AsNoTracking().SingleAsync(x => x.Id == item.Id)).Status);
        var latest = (await client.GetFromJsonAsync<DroneRegistryDto>(Path + "/" + item.Id))!;
        var patchKey = Guid.NewGuid().ToString("N");
        var patchBody = new { status = "RETIRED", reason = "Same-key concurrent update" };
        var patchRace = await Task.WhenAll(Write(client, HttpMethod.Patch, Path + "/" + item.Id, patchBody, patchKey, '"' + latest.Version + '"'), Write(client, HttpMethod.Patch, Path + "/" + item.Id, patchBody, patchKey, '"' + latest.Version + '"'));
        Assert.All(patchRace, x => Assert.Equal(HttpStatusCode.OK, x.StatusCode));
        Assert.Equal(await patchRace[0].Content.ReadFromJsonAsync<DroneRegistryDto>(), await patchRace[1].Content.ReadFromJsonAsync<DroneRegistryDto>());
        using var web = await WebCookieTestClient.Login(factory, sup.Email!); web.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        Assert.Equal(HttpStatusCode.OK, (await web.GetAsync(Path)).StatusCode);
        web.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", "invalid"); Assert.Equal(HttpStatusCode.Unauthorized, (await web.GetAsync(Path)).StatusCode);
        await using var docs = new CustomWebApplicationFactory("Development");
        using var docsClient = docs.CreateClient();
        using var swagger = await docsClient.GetAsync("/swagger/v1/swagger.json"); Assert.Equal(HttpStatusCode.OK, swagger.StatusCode);
        var doc = await swagger.Content.ReadFromJsonAsync<JsonElement>();
        var createSchema = doc.GetProperty("components").GetProperty("schemas").GetProperty("CreateDroneDto");
        foreach (var field in new[] { "serialNo", "status", "reason" }) Assert.Contains(field, createSchema.GetProperty("required").EnumerateArray().Select(x => x.GetString()));
        Assert.False(createSchema.GetProperty("additionalProperties").GetBoolean());
        if (Environment.GetEnvironmentVariable("RG_DRONE_SWAGGER") is { } file) await File.WriteAllTextAsync(file, doc.GetRawText());
        foreach (var path in new[] { Path, Path + "/{droneId}" }) foreach (var op in doc.GetProperty("paths").GetProperty(path).EnumerateObject())
        { Assert.Contains(op.Value.GetProperty("security").EnumerateArray(), x => x.TryGetProperty("Bearer", out _)); Assert.Contains(op.Value.GetProperty("security").EnumerateArray(), x => x.TryGetProperty("WebSession", out _) && (op.Name == "get" || x.TryGetProperty("CsrfToken", out _))); }
    }
    [Fact]
    public async Task NullablePatchValidationEmptyRegistryAndEveryNonSupervisorRoleKeepAuthority()
    {
        var isolated = new AuthenticationSqlServerFixture(); await isolated.InitializeAsync();
        try
        {
            var sup = await isolated.CreateUserAsync("drone-patch-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
            await using var factory = new AuthenticationWebApplicationFactory(isolated.ConnectionString);
            using var web = await WebCookieTestClient.Login(factory, sup.Email!);
            var empty = (await web.GetFromJsonAsync<DroneRegistryPageDto>(Path))!; Assert.Empty(empty.Items); Assert.Null(empty.NextCursor);
            var input = new CreateDroneDto(" VALID-" + Guid.NewGuid().ToString("N") + " ", "Original", "ACTIVE", "original-checklist", "Register test");
            foreach (var invalid in new[] { input with { SerialNo = " " }, input with { SerialNo = new string('x', 121) }, input with { SerialNo = "drone-\u00e9" }, input with { Status = "INACTIVE" }, input with { Reason = " " }, input with { ChecklistVersion = new string('x', 51) } })
                await Error(await Write(web, HttpMethod.Post, Path, invalid, Guid.NewGuid().ToString("N")), 400, "validation_error");
            using var created = await Write(web, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")); Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var item = (await created.Content.ReadFromJsonAsync<DroneRegistryDto>())!; var url = Path + "/" + item.Id;
            await Error(await Write(web, HttpMethod.Patch, url, new { reason = "No metadata" }, Guid.NewGuid().ToString("N"), created.Headers.ETag!.Tag), 400, "validation_error");
            await Error(await Write(web, HttpMethod.Patch, url, new { serialNo = "forbidden", reason = "Attempt serial change" }, Guid.NewGuid().ToString("N"), created.Headers.ETag.Tag), 400, "validation_error");
            await Error(await Write(web, HttpMethod.Patch, url, new { status = (string?)null, reason = "Invalid null status" }, Guid.NewGuid().ToString("N"), created.Headers.ETag.Tag), 400, "validation_error");
            using var changed = await Write(web, HttpMethod.Patch, url, new { model = (string?)null, reason = "Clear optional model only" }, Guid.NewGuid().ToString("N"), created.Headers.ETag.Tag);
            Assert.Equal(HttpStatusCode.OK, changed.StatusCode); var row = (await changed.Content.ReadFromJsonAsync<DroneRegistryDto>())!;
            Assert.Null(row.Model); Assert.Equal(item.ChecklistVersion, row.ChecklistVersion); Assert.Equal(item.Status, row.Status); Assert.Equal(item.SerialNo, row.SerialNo);
            await Error(await Write(web, HttpMethod.Patch, url, new { checklistVersion = "new-checklist", reason = "Stale request" }, Guid.NewGuid().ToString("N"), created.Headers.ETag.Tag), 409, "concurrency_conflict");
            using var next = await Write(web, HttpMethod.Patch, url, new { checklistVersion = (string?)null, status = "RETIRED", reason = "Retire and clear checklist" }, Guid.NewGuid().ToString("N"), changed.Headers.ETag!.Tag);
            Assert.Equal(HttpStatusCode.OK, next.StatusCode); row = (await next.Content.ReadFromJsonAsync<DroneRegistryDto>())!; Assert.Null(row.ChecklistVersion); Assert.Equal("RETIRED", row.Status);
            Assert.Empty((await web.GetFromJsonAsync<DroneRegistryPageDto>(Path + "?status=ACTIVE"))!.Items);
            foreach (var role in new[] { UserRoleCode.ProjectManager, UserRoleCode.DroneOperator, UserRoleCode.Reporter, UserRoleCode.RepairCrew })
            {
                var user = await isolated.CreateUserAsync("drone-denied-" + Guid.NewGuid().ToString("N"), "Current1!", role);
                using var caller = await WebCookieTestClient.Login(factory, user.Email!);
                await Error(await caller.GetAsync(Path), 403, "access_forbidden");
                await Error(await caller.GetAsync(url), 403, "access_forbidden");
                await Error(await Write(caller, HttpMethod.Post, Path, input, Guid.NewGuid().ToString("N")), 403, "access_forbidden");
                await Error(await Write(caller, HttpMethod.Patch, url, new { status = "ACTIVE", reason = "Denied update" }, Guid.NewGuid().ToString("N"), next.Headers.ETag!.Tag), 403, "access_forbidden");
            }
            await using var db = isolated.CreateDbContext(); Assert.Equal(1, await db.DroneDevices.CountAsync()); Assert.Equal(3, await db.AuditLogs.CountAsync(x => x.Source == "drone.registry.v1"));
            Assert.Equal(3, await db.IdempotencyRecords.CountAsync(x => x.Operation.StartsWith("drone.registry.")));
        }
        finally { await isolated.DisposeAsync(); }
    }

    private static async Task<HttpResponseMessage> Write(HttpClient client, HttpMethod method, string url, object body, string? key, string? etag = null)
    {
        using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
        if (key is not null) request.Headers.Add("Idempotency-Key", key);
        if (etag is not null) request.Headers.TryAddWithoutValidation("If-Match", etag);
        return await client.SendAsync(request);
    }
    private static async Task Error(HttpResponseMessage response, int status, string code)
    { using (response) { Assert.Equal(status, (int)response.StatusCode); var problem = await response.Content.ReadFromJsonAsync<JsonElement>(); Assert.Equal(code, problem.GetProperty("code").GetString()); Assert.True(problem.TryGetProperty("correlationId", out _)); } }
}
