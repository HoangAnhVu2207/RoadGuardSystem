using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using RoadGuardSystem.DTOs.Authentication;

namespace RoadGuardSystem.API.Authentication;

/// <summary>Explicit authentication policies only; business endpoints have no global limiter.</summary>
public static class AuthRateLimiting
{
    public const string Login = "auth-login";
    public const string Email = "auth-email";
    public const string Verify = "auth-verify";

    public static IServiceCollection AddAuthRateLimiting(this IServiceCollection services)
    {
        services.AddOptions<AuthRateLimitOptions>();
        services.AddSingleton<LoginAccountBudget>();
        services.AddScoped<LoginAccountRateLimitFilter>();
        services.AddRateLimiter(options =>
        {
            AddPolicy(options, Login, 30);
            AddPolicy(options, Email, 10);
            AddPolicy(options, Verify, 20);
            options.OnRejected = (context, token) => new ValueTask(RejectAsync(context.HttpContext, context.Lease, token));
        });
        return services;
    }

    private static void AddPolicy(RateLimiterOptions options, string name, int permits) =>
        options.AddPolicy(name, context =>
        {
            var settings = context.RequestServices.GetRequiredService<IOptions<AuthRateLimitOptions>>().Value;
            return settings.Enabled
                ? RateLimitPartition.GetFixedWindowLimiter(name + ":" + Peer(context), _ => Window(permits, settings.Window))
                : RateLimitPartition.GetNoLimiter(name);
        });

    internal static FixedWindowRateLimiterOptions Window(int permits, TimeSpan window) => new()
    {
        PermitLimit = permits,
        Window = window,
        QueueLimit = 0,
        AutoReplenishment = true
    };

    internal static string Peer(HttpContext context)
    {
        var address = context.Connection.RemoteIpAddress;
        return address is null ? "unknown-peer" : (address.IsIPv4MappedToIPv6 ? address.MapToIPv4() : address).ToString();
    }

    internal static async Task RejectAsync(HttpContext context, RateLimitLease lease, CancellationToken token)
    {
        var wait = lease.TryGetMetadata(MetadataName.RetryAfter, out var retry) ? retry : TimeSpan.FromMinutes(1);
        var seconds = Math.Max(1, (int)Math.Ceiling(wait.TotalSeconds));
        context.Response.StatusCode = StatusCodes.Status429TooManyRequests;
        context.Response.Headers.RetryAfter = seconds.ToString(CultureInfo.InvariantCulture);
        context.Response.Headers.CacheControl = "no-store";
        var problem = new ProblemDetails
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many authentication requests",
            Type = "https://www.rfc-editor.org/rfc/rfc6585#section-4",
            Instance = context.Request.Path
        };
        problem.Extensions["code"] = "rate_limited";
        problem.Extensions["retryAfterSeconds"] = seconds;
        problem.Extensions["correlationId"] = context.TraceIdentifier;
        await context.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", cancellationToken: token);
    }
}

/// <summary>DI overrides isolate test hosts; production defaults are not configuration-switchable.</summary>
public sealed class AuthRateLimitOptions
{
    public bool Enabled { get; set; } = true;
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

public sealed class LoginAccountBudget : IDisposable
{
    private readonly byte[] _salt = RandomNumberGenerator.GetBytes(32);
    private readonly PartitionedRateLimiter<string> _limiter;

    public LoginAccountBudget(IOptions<AuthRateLimitOptions> options)
    {
        _limiter = PartitionedRateLimiter.Create<string, string>(key =>
            RateLimitPartition.GetFixedWindowLimiter(key, _ => AuthRateLimiting.Window(5, options.Value.Window)));
    }

    public ValueTask<RateLimitLease> AcquireAsync(HttpContext context, string email)
    {
        // Same normalization as AuthService; no account-level lock across different peers.
        var value = Encoding.UTF8.GetBytes(AuthRateLimiting.Peer(context) + "\n" + email.Trim().ToUpperInvariant());
        var key = Convert.ToHexString(HMACSHA256.HashData(_salt, value));
        return _limiter.AcquireAsync(key, cancellationToken: context.RequestAborted);
    }

    public void Dispose()
    {
        _limiter.Dispose();
        CryptographicOperations.ZeroMemory(_salt);
    }
}

public sealed class LoginAccountRateLimitFilter(LoginAccountBudget budget, IOptions<AuthRateLimitOptions> options) : IAsyncActionFilter
{
    public async Task OnActionExecutionAsync(ActionExecutingContext context, ActionExecutionDelegate next)
    {
        var request = context.ActionArguments.Values.OfType<LoginRequestDto>().SingleOrDefault();
        if (!options.Value.Enabled || string.IsNullOrWhiteSpace(request?.Email))
        {
            await next();
            return;
        }
        using var lease = await budget.AcquireAsync(context.HttpContext, request.Email);
        if (lease.IsAcquired) await next();
        else
        {
            await AuthRateLimiting.RejectAsync(context.HttpContext, lease, context.HttpContext.RequestAborted);
            context.Result = new EmptyResult();
        }
    }
}
