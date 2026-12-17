using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.CookiePolicy;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using RoadGuardSystem.API.Extensions;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.aBusinessObjects.Commons;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

public sealed class DevelopmentCorsPolicyTests
{
    [Fact]
    public void ParsedOriginsAndEnvironmentKeepProductionExplicit()
    {
        var builder = new CorsPolicyBuilder();
        DevelopmentCors.Configure(builder, ["https://roadguard-fe-drone-web.vercel.app", "https://fe-drone-web.vercel.app"], true);
        var policy = builder.Build();
        foreach (var origin in new[] { "http://localhost:3000", "https://localhost:6789", "http://127.0.0.1:5173", "https://127.0.0.1:65535", "https://roadguard-fe-drone-web.vercel.app", "https://fe-drone-web.vercel.app" }) Assert.True(policy.IsOriginAllowed(origin), origin);
        foreach (var origin in new[] { "null", "*", "https://localhost.evil.com:3000", "https://evil-localhost:3000", "https://127.0.0.1.evil.com", "http://127.1:3000", "http://2130706433:3000", "https://user@localhost:3000", "https://localhost:0", "https://localhost:65536", "https://localhost:3000/path", "https://localhost:3000/", "https://localhost:3000?q=1", "https://localhost:3000#x", "ftp://localhost:3000", "https://localhost:", "https://localhost.:3000", "https://[::1]:3000", "https://untrusted.invalid" }) Assert.False(policy.IsOriginAllowed(origin), origin);
        var production = new CorsPolicyBuilder(); DevelopmentCors.Configure(production, ["https://fe-drone-web.vercel.app"], false);
        Assert.False(production.Build().IsOriginAllowed("https://localhost:4321"));
        Assert.True(production.Build().IsOriginAllowed("https://fe-drone-web.vercel.app"));
        var services = new ServiceCollection();
        services.AddDevelopmentBrowserCors(new ConfigurationBuilder().Build(), new FakeEnvironment { EnvironmentName = Environments.Production });
        Assert.DoesNotContain(services, x => x.ServiceType == typeof(ICorsService));
    }

    [Fact]
    public async Task ActualDevelopmentPipelineReturnsCorsWithoutBypassingCsrfOrAnonymousAuthority()
    {
        await using var factory = new CustomWebApplicationFactory("Development");
        using var configured = factory.WithWebHostBuilder(builder => builder.UseSetting("DevelopmentCors:AllowedOrigins:0", "https://roadguard-fe-drone-web.vercel.app"));
        using var client = configured.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        foreach (var origin in new[] { "https://localhost:3000", "http://127.0.0.1:6123", "https://roadguard-fe-drone-web.vercel.app" })
        {
            using var request = new HttpRequestMessage(HttpMethod.Options, "/api/v1/auth/web/login");
            request.Headers.Add("Origin", origin); request.Headers.Add("Access-Control-Request-Method", "POST"); request.Headers.Add("Access-Control-Request-Headers", "content-type,x-csrf-token");
            using var preflight = await client.SendAsync(request); Assert.Equal(HttpStatusCode.NoContent, preflight.StatusCode);
            Assert.Equal(origin, Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Origin"))); Assert.Equal("true", Assert.Single(preflight.Headers.GetValues("Access-Control-Allow-Credentials"))); Assert.Contains("Origin", string.Join(",", preflight.Headers.Vary));
            client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", origin);
            var credentials = new { email = $"unregistered@{new Uri(origin).Host}.example.invalid", password = "NotARealPassword1!" };
            using var denied = await client.PostAsJsonAsync("/api/v1/auth/web/login", credentials);
            Assert.Equal(HttpStatusCode.Forbidden, denied.StatusCode); Assert.Contains("csrf_failed", await denied.Content.ReadAsStringAsync()); Assert.Equal(origin, Assert.Single(denied.Headers.GetValues("Access-Control-Allow-Origin")));
            using var bad = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/web/login") { Content = JsonContent.Create(credentials) }; bad.Headers.Add("X-CSRF-TOKEN", "invalid");
            using var invalid = await client.SendAsync(bad); Assert.Equal(HttpStatusCode.Forbidden, invalid.StatusCode);
            using var anonymous = await client.GetAsync("/api/v1/drones"); Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
            using var csrf = await client.GetAsync("/api/v1/auth/web/csrf"); Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
            var cookies = csrf.Headers.TryGetValues("Set-Cookie", out var values) ? values.ToArray() : [];
            foreach (var cookie in cookies) { Assert.Contains("secure", cookie, StringComparison.OrdinalIgnoreCase); Assert.Contains("httponly", cookie, StringComparison.OrdinalIgnoreCase); }
        }
        client.DefaultRequestHeaders.Remove("Origin"); client.DefaultRequestHeaders.Add("Origin", "https://localhost.evil.com:3000");
        using var negative = await client.GetAsync("/api/v1/auth/web/csrf"); Assert.False(negative.Headers.Contains("Access-Control-Allow-Origin"));
    }

    [Fact]
    public void ServerOptInUsesParserButDefaultProductionPolicyIsUnchanged()
    {
        foreach (var enabled in new[] { false, true })
        {
            var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ServerDeployment:Enabled"] = "true",
                ["ServerDeployment:KeyPath"] = Path.GetTempPath(),
                ["ServerDeployment:AllowedOrigins:0"] = "https://roadguard-fe-drone-web.vercel.app",
                ["ServerDeployment:AllowedOrigins:1"] = "https://fe-drone-web.vercel.app",
                ["ServerDeployment:CrossSiteWebOrigins:0"] = "https://fe-drone-web.vercel.app",
                ["ServerDeployment:AllowLoopbackTestOrigins"] = enabled.ToString()
            }).Build();
            var services = new ServiceCollection(); services.AddLogging(); services.AddRoadGuardServerDeployment(config, "Production");
            using var provider = services.BuildServiceProvider();
            var policy = provider.GetRequiredService<IOptions<CorsOptions>>().Value.GetPolicy(ServerDeployment.CorsPolicy)!;
            Assert.Equal(enabled, policy.IsOriginAllowed("http://localhost:3000")); Assert.Equal(enabled, policy.IsOriginAllowed("https://127.0.0.1:6123"));
            Assert.True(policy.IsOriginAllowed("https://roadguard-fe-drone-web.vercel.app")); Assert.True(policy.IsOriginAllowed("https://fe-drone-web.vercel.app"));
            Assert.False(policy.IsOriginAllowed("https://localhost.evil.com:3000")); Assert.True(policy.SupportsCredentials);
            var cookies = provider.GetRequiredService<IOptions<CookiePolicyOptions>>().Value;
            Assert.NotNull(cookies.OnAppendCookie);
            Assert.NotNull(cookies.OnDeleteCookie);
            foreach (var name in new[] { "__Host-RoadGuardSession", "__Host-RoadGuardRenewal", "__Host-RoadGuardCsrf", "other" })
                foreach (var origin in new[] { "https://fe-drone-web.vercel.app", "https://roadguard-fe-drone-web.vercel.app", "https://evil.invalid", "" })
                {
                    var context = new DefaultHttpContext();
                    if (origin.Length > 0) context.Request.Headers.Origin = origin;
                    var expected = origin == "https://fe-drone-web.vercel.app" && name != "other"
                        ? SameSiteMode.None : SameSiteMode.Lax;
                    var appended = new CookieOptions { SameSite = SameSiteMode.Lax, Secure = true, HttpOnly = true, Path = "/" };
                    var deleted = new CookieOptions { SameSite = SameSiteMode.Lax, Secure = true, HttpOnly = true, Path = "/" };
                    cookies.OnAppendCookie(new AppendCookieContext(context, appended, name, "value"));
                    cookies.OnDeleteCookie(new DeleteCookieContext(context, deleted, name));
                    foreach (var cookie in new[] { appended, deleted })
                    {
                        Assert.Equal(expected, cookie.SameSite);
                        Assert.True(cookie.Secure);
                        Assert.True(cookie.HttpOnly);
                        Assert.Equal("/", cookie.Path);
                    }
                }

        }
    }

    private sealed class FakeEnvironment : IHostEnvironment
    { public string EnvironmentName { get; set; } = ""; public string ApplicationName { get; set; } = ""; public string ContentRootPath { get; set; } = ""; public Microsoft.Extensions.FileProviders.IFileProvider ContentRootFileProvider { get; set; } = new Microsoft.Extensions.FileProviders.NullFileProvider(); }
}
