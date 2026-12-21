using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RoadGuardSystem.API.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

[Collection(AuthenticationApiFixture.Name)]
public sealed class DevelopmentCorsHttpTests(AuthenticationSqlServerFixture sql)
{
    [Fact]
    public async Task TwoLocalPortsAndExplicitVercelKeepCookieCsrfAndAuthority()
    {
        var user = await sql.CreateUserAsync("local-cors-" + Guid.NewGuid().ToString("N"), "Current1!", UserRoleCode.Supervisor);
        await using var factory = new AuthenticationWebApplicationFactory(sql.ConnectionString, configureTestServices: services =>
        {
            services.AddCors(o => o.AddPolicy(DevelopmentCors.Policy, p => DevelopmentCors.Configure(p, ["https://roadguard-fe-drone-web.vercel.app"], true)));
            services.AddTransient<IStartupFilter, CorsStartup>();
        });
        using var client = await WebCookieTestClient.Login(factory, user.Email!);
        foreach (var origin in new[] { "https://localhost:3000", "http://127.0.0.1:6123", "https://roadguard-fe-drone-web.vercel.app" })
        {
            using var preflight = new HttpRequestMessage(HttpMethod.Options, "/api/v1/drones");
            preflight.Headers.Add("Origin", origin); preflight.Headers.Add("Access-Control-Request-Method", "POST"); preflight.Headers.Add("Access-Control-Request-Headers", "content-type,x-csrf-token,idempotency-key");
            using var response = await client.SendAsync(preflight); Assert.Equal(HttpStatusCode.NoContent, response.StatusCode); AssertCors(response, origin);
            client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", origin);
            using var read = await client.GetAsync("/api/v1/drones?limit=1"); Assert.Equal(HttpStatusCode.OK, read.StatusCode); AssertCors(read, origin);
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/drones") { Content = JsonContent.Create(new { serialNo = "CORS-" + Guid.NewGuid().ToString("N"), status = "ACTIVE", reason = "Isolated CORS test" }) };
            request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var created = await client.SendAsync(request); Assert.Equal(HttpStatusCode.Created, created.StatusCode); AssertCors(created, origin);
        }
        client.DefaultRequestHeaders.Remove("X-CSRF-TOKEN");
        using var missing = await client.PostAsJsonAsync("/api/v1/drones", new { }); Assert.Equal(HttpStatusCode.Forbidden, missing.StatusCode); Assert.Contains("csrf_failed", await missing.Content.ReadAsStringAsync());
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", "invalid");
        using var invalid = await client.PostAsJsonAsync("/api/v1/drones", new { }); Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);
        client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", "https://localhost.evil.com:3000");
        using var negative = await client.GetAsync("/api/v1/drones"); Assert.False(negative.Headers.Contains("Access-Control-Allow-Origin"));
        using var anonymous = factory.CreateClient(new() { BaseAddress = new Uri("https://localhost") }); anonymous.DefaultRequestHeaders.Add("Origin", "https://localhost:3000");
        Assert.Equal(HttpStatusCode.Unauthorized, (await anonymous.GetAsync("/api/v1/drones")).StatusCode);
        using var csrf = await anonymous.GetAsync("/api/v1/auth/web/csrf"); var token = (await csrf.Content.ReadFromJsonAsync<System.Text.Json.JsonElement>()).GetProperty("requestToken").GetString();
        using var login = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/web/login") { Content = JsonContent.Create(new { email = user.Email, password = "Current1!" }) }; login.Headers.Add("X-CSRF-TOKEN", token);
        using var logged = await anonymous.SendAsync(login); Assert.Equal(HttpStatusCode.OK, logged.StatusCode);
        var cookie = Assert.Single(logged.Headers.GetValues("Set-Cookie"), x => x.StartsWith("__Host-RoadGuardSession=", StringComparison.Ordinal)); Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase);
    }
    private static void AssertCors(HttpResponseMessage response, string origin)
    { Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin"))); Assert.Equal("true", Assert.Single(response.Headers.GetValues("Access-Control-Allow-Credentials"))); Assert.Contains("Origin", string.Join(",", response.Headers.Vary)); }
    private sealed class CorsStartup : IStartupFilter
    { public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app => { app.UseCors(DevelopmentCors.Policy); next(app); }; }
}
