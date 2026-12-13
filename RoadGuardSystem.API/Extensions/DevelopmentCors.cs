using Microsoft.AspNetCore.Cors.Infrastructure;

namespace RoadGuardSystem.API.Extensions;

/// <summary>Local browser origins only in Development; production keeps its explicit policy.</summary>
public static class DevelopmentCors
{
    public const string Policy = "DevelopmentBrowser";

    public static IServiceCollection AddDevelopmentBrowserCors(this IServiceCollection services, IConfiguration config, IHostEnvironment environment)
    {
        if (!environment.IsDevelopment()) return services;
        var origins = (config.GetSection("DevelopmentCors:AllowedOrigins").Get<string[]>() ?? [])
            .Concat(config.GetSection("Handoff:AllowedOrigins").Get<string[]>() ?? [])
            .Concat(config.GetSection("ServerDeployment:AllowedOrigins").Get<string[]>() ?? [])
            .Concat((Environment.GetEnvironmentVariable("RG_FE_ORIGINS") ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries))
            .ToArray();
        if (origins.Any(origin => !TryOrigin(origin, out _)))
            throw new InvalidOperationException("Development CORS requires explicit HTTP(S) origins; wildcards, paths and credentials are invalid.");
        services.AddCors(options => options.AddPolicy(Policy, policy => Configure(policy, origins, true)));
        return services;
    }

    public static void Configure(CorsPolicyBuilder policy, string[] explicitOrigins, bool development)
    {
        // Include explicit origins in the predicate: WithOrigins alone cannot express arbitrary local ports.
        policy.SetIsOriginAllowed(origin => TryOrigin(origin, out var uri) &&
            (explicitOrigins.Contains(origin, StringComparer.OrdinalIgnoreCase) ||
             development && (uri!.Host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || uri.Host == "127.0.0.1")))
            .AllowAnyHeader().AllowAnyMethod().AllowCredentials()
            .WithExposedHeaders("ETag", "Location", "X-Correlation-ID", "Retry-After");
    }

    private static bool TryOrigin(string origin, out Uri? uri)
    {
        uri = null;
        if (string.IsNullOrEmpty(origin) || origin.Any(char.IsWhiteSpace) || origin.Contains('\\') || origin.EndsWith('/') ||
            !Uri.TryCreate(origin, UriKind.Absolute, out var parsed) || parsed.Scheme is not ("http" or "https") ||
            parsed.UserInfo.Length != 0 || parsed.AbsolutePath != "/" || parsed.Query.Length != 0 || parsed.Fragment.Length != 0)
            return false;
        // Reject URI parser normalizations such as 127.1, integer/hex IPs, encoded hosts and empty ports.
        var authority = origin[(origin.IndexOf("://", StringComparison.Ordinal) + 3)..];
        var host = parsed.Host;
        if (host.Contains('*') || authority.Contains('%') || authority.EndsWith(':') || parsed.Port is < 1 or > 65535) return false;
        var expected = host + (parsed.IsDefaultPort ? "" : ":" + parsed.Port);
        if (!authority.Equals(expected, StringComparison.OrdinalIgnoreCase) &&
            !authority.Equals(host + ":" + parsed.Port, StringComparison.OrdinalIgnoreCase)) return false;
        uri = parsed;
        return true;
    }
}
