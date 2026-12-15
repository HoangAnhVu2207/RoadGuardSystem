using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.BusinessObjects.Catalogs;
using RoadGuardSystem.DTOs.Defects;
using Xunit;

namespace RoadGuardSystem.ApiTests.Defects;

public sealed class DefectTypesHttpTests
{
    [Theory]
    [InlineData(UserRoleCode.ProjectManager, false)]
    [InlineData(UserRoleCode.Supervisor, true)]
    public async Task CatalogReturnsOnlyActiveFixedCodesInOrder(UserRoleCode role, bool bearer)
    {
        var sql = new AuthenticationSqlServerFixture();
        await sql.InitializeAsync();
        try
        {
            const string path = "/api/v1/catalog/defect-types";
            var actor = await sql.CreateUserAsync("catalog-reader", "Current1!", role);
            var crew = await sql.CreateUserAsync("catalog-crew", "Current1!", UserRoleCode.RepairCrew);
            await using (var db = sql.CreateDbContext())
            {
                db.DefectTypes.AddRange(
                    DefectType.Create("TRANSVERSE_CRACK", "Transverse"),
                    DefectType.Create("REPAIR_PATCH", "Patch"),
                    DefectType.Create("POTHOLE", "Pothole", "Internal description"),
                    DefectType.Create("OBLIQUE_CRACK", "Oblique", isActive: false),
                    DefectType.Create("longitudinal_crack", "Legacy code with different casing"),
                    DefectType.Create("ALLIGATOR_CRACK", "Alligator"),
                    DefectType.Create("CRACK", "Legacy crack"));
                await db.SaveChangesAsync();
            }

            await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
            using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
            using var unauthorizedRole = await BearerClient(factory, crew.Email!);
            using var client = bearer
                ? await BearerClient(factory, actor.Email!)
                : await WebCookieTestClient.Login(factory, actor.Email!);
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");

            Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync(path)).StatusCode);
            Assert.Equal(HttpStatusCode.Forbidden, (await unauthorizedRole.GetAsync(path)).StatusCode);
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var rows = (await response.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray().ToArray();
            Assert.Collection(rows,
                row => AssertOption(row, "ALLIGATOR_CRACK", "Alligator"),
                row => AssertOption(row, "POTHOLE", "Pothole"),
                row => AssertOption(row, "REPAIR_PATCH", "Patch"),
                row => AssertOption(row, "TRANSVERSE_CRACK", "Transverse"));

            await using var isolatedDb = sql.CreateDbContext();
            await isolatedDb.DefectTypes.ExecuteUpdateAsync(update => update.SetProperty(type => type.IsActive, false));
            Assert.Empty((await client.GetFromJsonAsync<DefectTypeOptionDto[]>(path))!);
        }
        finally { await sql.DisposeAsync(); }
    }

    [Fact]
    public async Task SupervisorCannotWriteCatalogueAndHistoricalAdminRowsStayReadable()
    {
        var sql = new AuthenticationSqlServerFixture();
        await sql.InitializeAsync();
        try
        {
            const string path = "/api/v1/catalog/defect-types/admin";
            var pm = await sql.CreateUserAsync("catalog-admin-pm", "Current1!", UserRoleCode.ProjectManager);
            var supervisor = await sql.CreateUserAsync("catalog-admin-sup", "Current1!", UserRoleCode.Supervisor);
            await using var db = sql.CreateDbContext();
            db.DefectTypes.AddRange(DefectType.Create("POTHOLE", "Pothole"),
                DefectType.Create("RETIRED_LEGACY", "Historical label", isActive: false));
            await db.SaveChangesAsync();

            await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString);
            using var client = await WebCookieTestClient.Login(factory, supervisor.Email!);
            using var pmWeb = await WebCookieTestClient.Login(factory, pm.Email!);
            Assert.Equal(HttpStatusCode.Forbidden, (await pmWeb.GetAsync(path)).StatusCode);
            var before = (await client.GetFromJsonAsync<DefectTypeAdminDto[]>(path))!;
            var active = Assert.Single(before, row => row.Code == "POTHOLE");
            var retired = Assert.Single(before, row => row.Code == "RETIRED_LEGACY");
            Assert.False(retired.IsActive);
            var auditCount = await db.AuditLogs.CountAsync();
            var receiptCount = await db.IdempotencyRecords.CountAsync();
            var outboxCount = await db.OutboxMessages.CountAsync();

            var input = new CreateDefectTypeDto("NEW_DAMAGE", "New damage", "Demo", true, "Add code");
            var key = Guid.NewGuid().ToString("N");
            client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
            using var missingCsrf = await Write(HttpMethod.Post, path, input, key);
            Assert.Equal(HttpStatusCode.Forbidden, missingCsrf.StatusCode);
            client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid");
            using var invalidCsrf = await Write(HttpMethod.Post, path, input, key);
            Assert.Equal(HttpStatusCode.Forbidden, invalidCsrf.StatusCode);
            await WebCookieTestClient.RefreshCsrf(client);

            await AssertDenied(Write(HttpMethod.Post, path, input, key));
            await AssertDenied(Write(HttpMethod.Post, path, input, key));
            await AssertDenied(Write(HttpMethod.Put, path + "/POTHOLE",
                new UpdateDefectTypeDto("Renamed", null, true, "Rename"), Guid.NewGuid().ToString("N"), active.Version));
            await AssertDenied(Write(HttpMethod.Put, path + "/POTHOLE",
                new UpdateDefectTypeDto(active.Name, null, false, "Retire"), Guid.NewGuid().ToString("N"), active.Version));
            await AssertDenied(Write(HttpMethod.Put, path + "/RETIRED_LEGACY",
                new UpdateDefectTypeDto(retired.Name, null, true, "Reactivate"), Guid.NewGuid().ToString("N"), retired.Version));

            Assert.Equal(before, await client.GetFromJsonAsync<DefectTypeAdminDto[]>(path));
            Assert.Equal(auditCount, await db.AuditLogs.CountAsync());
            Assert.Equal(receiptCount, await db.IdempotencyRecords.CountAsync());
            Assert.Equal(outboxCount, await db.OutboxMessages.CountAsync());

            async Task<HttpResponseMessage> Write(HttpMethod method, string url, object body, string requestKey,
                string? version = null)
            {
                using var request = new HttpRequestMessage(method, url) { Content = JsonContent.Create(body) };
                request.Headers.Add("Idempotency-Key", requestKey);
                if (version is not null) request.Headers.Add("If-Match", '"' + version + '"');
                return await client.SendAsync(request);
            }
        }
        finally { await sql.DisposeAsync(); }
    }

    private static async Task<HttpClient> BearerClient(AuthenticationWebApplicationFactory factory, string email)
    {
        var client = factory.CreateClient();
        using var login = await client.PostAsJsonAsync("/api/v1/auth/login", new { email, password = "Current1!" });
        login.EnsureSuccessStatusCode();
        client.DefaultRequestHeaders.Authorization = new("Bearer",
            (await login.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("accessToken").GetString());
        return client;
    }

    private static async Task AssertDenied(Task<HttpResponseMessage> request)
    {
        using var response = await request;
        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        Assert.Equal("access_forbidden",
            (await response.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }

    private static void AssertOption(JsonElement option, string code, string name)
    {
        Assert.Equal(2, option.EnumerateObject().Count());
        Assert.Equal(code, option.GetProperty("code").GetString());
        Assert.Equal(name, option.GetProperty("name").GetString());
    }
}
