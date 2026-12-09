using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Configuration;
using RoadGuardSystem.ApiTests.Infrastructure;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.Services.Authentication;
using RoadGuardSystem.Services.Options;
using Xunit;

namespace RoadGuardSystem.ApiTests.Authentication;

public sealed class AuthRateLimitHttpTests
{
    [Fact]
    public async Task LoginAliasesShareNormalizedAccountBudgetBeforeCredentialVerification()
    {
        using var host = Host();
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        for (var i = 0; i < 5; i++)
        {
            using var accepted = await client.PostAsJsonAsync(i % 2 == 0 ? "/api/v1/auth/login" : "/api/v1/auth/android/login",
                new { email = i % 2 == 0 ? "person@example.test" : "PERSON@example.test", password = "Wrong1!" });
            Assert.Equal(HttpStatusCode.Unauthorized, accepted.StatusCode);
        }
        using var csrf = await client.GetAsync("/api/v1/auth/web/csrf");
        client.DefaultRequestHeaders.Add("X-CSRF-TOKEN", (await csrf.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("requestToken").GetString());
        using var denied = await client.PostAsJsonAsync("/api/v1/auth/web/login", new { email = "person@example.test", password = "Wrong1!" });
        await AssertLimit(denied);
        Assert.Equal(5, host.Services.GetRequiredService<CountingAuth>().LoginCalls);
        using var otherAccount = await client.PostAsJsonAsync("/api/v1/auth/login", new { email = "other@example.test", password = "Wrong1!" });
        Assert.Equal(HttpStatusCode.Unauthorized, otherAccount.StatusCode);
    }

    [Theory]
    [InlineData("login", 30)]
    [InlineData("email", 10)]
    [InlineData("verify", 20)]
    public async Task InvalidBodiesCannotBypassIpBudgetAndAuthExhaustionDoesNotLimitBusiness(string group, int permits)
    {
        using var host = Host();
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var routes = group switch
        {
            "login" => new[] { "/api/v1/auth/login", "/api/v1/auth/android/login", "/api/v1/auth/web/login" },
            "email" => new[] { "/api/v1/auth/reporter-registrations", "/api/v1/auth/reporter-registrations/resend", "/api/v1/auth/reporter/password-reset/request", "/api/v1/auth/password-recovery-requests" },
            _ => new[] { "/api/v1/auth/reporter-registrations/verify", "/api/v1/auth/reporter/password-reset/confirm" }
        };
        for (var i = 0; i < permits; i++)
        {
            using var accepted = await client.PostAsJsonAsync(routes[i % routes.Length], new { });
            Assert.Equal(HttpStatusCode.BadRequest, accepted.StatusCode);
        }
        using var denied = await client.PostAsJsonAsync(routes[0], new { });
        await AssertLimit(denied);
        foreach (var path in new[]
        {
            "/api/v1/uploads", $"/api/v1/processing-jobs/{Guid.NewGuid()}/retry",
            $"/api/v1/projects/{Guid.NewGuid()}/offline/packages/export", "/api/v1/auth/refresh",
            "/api/v1/auth/android/refresh", "/api/v1/auth/web/renew", "/api/v1/auth/web/logout"
        })
        {
            using var excluded = await client.PostAsJsonAsync(path, new { });
            Assert.NotEqual(HttpStatusCode.TooManyRequests, excluded.StatusCode);
            Assert.NotEqual(HttpStatusCode.NotFound, excluded.StatusCode);
        }
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        using var csrf = await client.GetAsync("/api/v1/auth/web/csrf");
        Assert.Equal(HttpStatusCode.OK, csrf.StatusCode);
        Assert.Equal(0, host.Services.GetRequiredService<CountingAuth>().LoginCalls);
    }

    [Fact]
    public async Task OnlyExpectedAuthActionsOptIn()
    {
        using var host = Host();
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        using var health = await client.GetAsync("/health");
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);

        var policies = host.Services.GetRequiredService<EndpointDataSource>().Endpoints
            .OfType<RouteEndpoint>()
            .Where(endpoint => endpoint.Metadata.GetMetadata<EnableRateLimitingAttribute>() is not null)
            .Select(endpoint =>
            {
                Assert.Equal(new[] { "POST" }, endpoint.Metadata.GetRequiredMetadata<HttpMethodMetadata>().HttpMethods);
                return endpoint.RoutePattern.RawText + "=" +
                    endpoint.Metadata.GetRequiredMetadata<EnableRateLimitingAttribute>().PolicyName;
            })
            .OrderBy(value => value, StringComparer.Ordinal);
        const string prefix = "api/v{version:apiVersion}/auth/";
        Assert.Equal(new[]
        {
            prefix + "android/login=auth-login",
            prefix + "login=auth-login",
            prefix + "password-recovery-requests=auth-email",
            prefix + "reporter-registrations/resend=auth-email",
            prefix + "reporter-registrations/verify=auth-verify",
            prefix + "reporter-registrations=auth-email",
            prefix + "reporter/password-reset/confirm=auth-verify",
            prefix + "reporter/password-reset/request=auth-email",
            prefix + "web/login=auth-login"
        }.OrderBy(value => value, StringComparer.Ordinal), policies);
    }

    [Fact]
    public async Task RejectedLoginExposesWaitToBrowserAndPreflightRemainsAvailable()
    {
        using var host = Host("Development");
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        const string origin = "https://localhost:3000";
        const string path = "/api/v1/auth/login";
        client.DefaultRequestHeaders.Add("Origin", origin);
        for (var i = 0; i < 5; i++)
        {
            using var accepted = await client.PostAsJsonAsync(path, new { email = "same@example.test", password = "Wrong1!" });
            Assert.Equal(HttpStatusCode.Unauthorized, accepted.StatusCode);
        }

        using var denied = await client.PostAsJsonAsync(path, new { email = "same@example.test", password = "Wrong1!" });
        await AssertLimit(denied);
        Assert.Equal(origin, Assert.Single(denied.Headers.GetValues("Access-Control-Allow-Origin")));
        Assert.Contains("Retry-After", denied.Headers.GetValues("Access-Control-Expose-Headers")
            .SelectMany(value => value.Split(',', StringSplitOptions.TrimEntries)), StringComparer.OrdinalIgnoreCase);

        using var preflight = new HttpRequestMessage(HttpMethod.Options, path);
        preflight.Headers.Add("Access-Control-Request-Method", "POST");
        preflight.Headers.Add("Access-Control-Request-Headers", "content-type");
        using var response = await client.SendAsync(preflight);
        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(origin, Assert.Single(response.Headers.GetValues("Access-Control-Allow-Origin")));
    }

    [Fact]
    public async Task ExhaustedAccountBecomesEligibleAfterItsWindow()
    {
        using var host = Host(window: TimeSpan.FromSeconds(3));
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var payload = new { email = "same@example.test", password = "Wrong1!" };
        var firstWindow = await Task.WhenAll(Enumerable.Range(0, 6)
            .Select(_ => client.PostAsJsonAsync("/api/v1/auth/login", payload)));
        try
        {
            Assert.Equal(5, firstWindow.Count(response => response.StatusCode == HttpStatusCode.Unauthorized));
            var denied = Assert.Single(firstWindow.Where(response => response.StatusCode == HttpStatusCode.TooManyRequests));
            await AssertLimit(denied);
            // PartitionedRateLimiter replenishes on its own periodic heartbeat.
            await Task.Delay(denied.Headers.RetryAfter!.Delta!.Value + TimeSpan.FromSeconds(1));
            using var retried = await client.PostAsJsonAsync("/api/v1/auth/login", payload);
            Assert.Equal(HttpStatusCode.Unauthorized, retried.StatusCode);
        }
        finally { foreach (var response in firstWindow) response.Dispose(); }
    }

    [Fact]
    public async Task SpoofedForwardedForCannotResetUntrustedPeerQuota()
    {
        using var host = Host();
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        for (var i = 0; i < 6; i++)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            { Content = JsonContent.Create(new { email = "person@example.test", password = "Wrong1!" }) };
            request.Headers.Add("X-Forwarded-For", $"203.0.113.{i + 1}");
            using var response = await client.SendAsync(request);
            if (i == 5) await AssertLimit(response);
            else Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        }
    }

    [Fact]
    public async Task ConcurrentLoginAdmissionNeverCallsCredentialServiceMoreThanFiveTimes()
    {
        using var host = Host();
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        var replies = await Task.WhenAll(Enumerable.Range(0, 20).Select(_ => client.PostAsJsonAsync("/api/v1/auth/login",
            new { email = "same@example.test", password = "Wrong1!" })));
        try
        {
            Assert.Equal(5, replies.Count(r => r.StatusCode == HttpStatusCode.Unauthorized));
            Assert.Equal(15, replies.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
            Assert.Equal(5, host.Services.GetRequiredService<CountingAuth>().LoginCalls);
        }
        finally { foreach (var response in replies) response.Dispose(); }
    }

    [Fact]
    public async Task TrustedProxySeparatesClientsAndGroupsInvalidForwardingWithThePeer()
    {
        using var host = Host(trustedProxy: "192.0.2.10");
        using var client = host.CreateClient(new() { BaseAddress = new Uri("https://localhost") });
        async Task<HttpResponseMessage> Login(string? forwarding)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/v1/auth/login")
            { Content = JsonContent.Create(new { email = "person@example.test", password = "Wrong1!" }) };
            if (forwarding is not null) request.Headers.Add("X-Forwarded-For", forwarding);
            return await client.SendAsync(request);
        }

        for (var i = 0; i < 5; i++)
        {
            using var admitted = await Login("203.0.113.10");
            Assert.Equal(HttpStatusCode.Unauthorized, admitted.StatusCode);
        }
        using var denied = await Login("::ffff:203.0.113.10");
        await AssertLimit(denied);
        using var distinct = await Login("2001:db8::20");
        Assert.Equal(HttpStatusCode.Unauthorized, distinct.StatusCode);

        for (var i = 0; i < 5; i++)
        {
            using var fallback = await Login(null);
            Assert.Equal(HttpStatusCode.Unauthorized, fallback.StatusCode);
        }
        using var malformed = await Login("203.0.113.10, 203.0.113.11");
        await AssertLimit(malformed);
        using var endpoint = await Login("[2001:db8::20]:443");
        await AssertLimit(endpoint);
    }

    private static Microsoft.AspNetCore.Mvc.Testing.WebApplicationFactory<Program> Host(
        string environment = "Production", TimeSpan? window = null, string? trustedProxy = null) =>
        new CustomWebApplicationFactory(environment).WithWebHostBuilder(builder =>
            builder.ConfigureAppConfiguration((_, config) => config.AddInMemoryCollection(
                new Dictionary<string, string?> { ["AuthRateLimit:TrustedProxy"] = trustedProxy }))
            .ConfigureServices(services =>
        {
            services.RemoveAll<IAuthService>();
            services.AddSingleton<CountingAuth>();
            services.AddSingleton<IAuthService>(sp => sp.GetRequiredService<CountingAuth>());
            services.PostConfigure<IdentityOnboardingOptions>(options =>
                options.Secret = Convert.ToBase64String(new byte[32]));
            if (window is { } duration)
                services.PostConfigure<AuthRateLimitOptions>(options => options.Window = duration);
            services.AddTransient<IStartupFilter, TestPeer>();
        }));

    private static async Task AssertLimit(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.True(response.Headers.CacheControl?.NoStore);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal("rate_limited", body.GetProperty("code").GetString());
        var seconds = body.GetProperty("retryAfterSeconds").GetInt32();
        Assert.InRange(seconds, 1, 60);
        Assert.Equal(seconds, (int)response.Headers.RetryAfter!.Delta!.Value.TotalSeconds);
        Assert.Equal(Assert.Single(response.Headers.GetValues("X-Correlation-ID")), body.GetProperty("correlationId").GetString());
    }

    private sealed class TestPeer : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, following) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse("192.0.2.10");
                return following(context);
            });
            next(app);
        };
    }

    private sealed class CountingAuth : IAuthService
    {
        private int _calls;
        public int LoginCalls => Volatile.Read(ref _calls);
        public Task<AuthResult> LoginAsync(LoginCommand command, CancellationToken cancellationToken = default)
        { Interlocked.Increment(ref _calls); return Task.FromResult(new AuthResult(AuthStatus.InvalidCredentials)); }
        public Task<AuthResult> RefreshAsync(RefreshCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> LogoutAsync(Guid sessionId, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> LogoutAsync(Guid userId, Guid sessionId, string idempotencyKey, Guid? correlationId = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<PasswordRecoveryResult> RequestPasswordRecoveryAsync(PasswordRecoveryCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> ChangePasswordAsync(ChangePasswordCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public Task<AuthResult> CompleteForcedPasswordChangeAsync(ForcedPasswordChangeCommand command, CancellationToken cancellationToken = default) => throw new NotSupportedException();
    }
}
