using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.BusinessObjects.Identity;
using RoadGuardSystem.Services.Authentication;

namespace RoadGuardSystem.API.Authentication;

internal static class WebCookieConfiguration
{
    internal const string Scheme = "RoadGuardWeb";
    internal const string UserScheme = "RoadGuardUser";
    internal const string CookieName = "__Host-RoadGuardSession";
    internal const string RenewalCookieName = "__Host-RoadGuardRenewal";
    internal const string CsrfCookieName = "__Host-RoadGuardCsrf";

    internal static void ApplyCrossSitePolicy(HttpContext context, string name, CookieOptions cookie, string[] origins)
    {
        if (name is not (CookieName or RenewalCookieName or CsrfCookieName)) return;
        var requestOrigins = context.Request.Headers.Origin;
        if (requestOrigins.Count != 1 || !origins.Contains(requestOrigins[0], StringComparer.Ordinal)) return;
        cookie.SameSite = SameSiteMode.None;
        cookie.Secure = true;
    }


    internal static string SelectScheme(HttpContext context)
    {
        if (context.Request.Headers.ContainsKey("Authorization"))
            return Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme;
        return IsCookieEligibleRequest(context) && context.Request.Cookies.ContainsKey(CookieName)
            ? Scheme
            : Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme;
    }

    internal static bool IsCookieEligibleRequest(HttpContext context) =>
        context.GetEndpoint()?.Metadata.GetMetadata<WebCookieEligibleAttribute>() is not null ||
        IsCookieEligibleRequest(context.Request.Method, context.Request.Path);

    internal static bool IsCookieEligibleRequest(string method, PathString requestPath)
    {
        var path = requestPath.Value ?? "";
        // Normalize one optional trailing slash, without admitting extra segments.
        if (path.EndsWith('/')) path = path[..^1];
        if (path.Equals("/api/v1/me/inspection-tasks", StringComparison.OrdinalIgnoreCase))
            return HttpMethods.IsGet(method);
        var parts = path.Split('/');
        if (parts.Length >= 4 && parts[0] == "" &&
            parts[1].Equals("api", StringComparison.OrdinalIgnoreCase) &&
            parts[2].Equals("v1", StringComparison.OrdinalIgnoreCase) &&
            parts[3].Equals("notifications", StringComparison.OrdinalIgnoreCase))
        {
            if (parts.Length == 4) return HttpMethods.IsGet(method);
            if (!Guid.TryParse(parts[4], out _)) return false;
            if (parts.Length == 5) return HttpMethods.IsGet(method);
            return parts.Length == 6 && parts[5].Equals("read", StringComparison.OrdinalIgnoreCase)
                && HttpMethods.IsPost(method);
        }
        return IsCookieEligiblePath(requestPath);
    }

    internal static bool IsCookieEligiblePath(PathString requestPath)
    {
        var path = requestPath.Value ?? "";
        return path.Equals("/api/v1/me", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/profile", StringComparison.OrdinalIgnoreCase)
            || path.Equals("/api/v1/auth/change-password", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/reports", StringComparison.OrdinalIgnoreCase)
            || path.StartsWith("/api/v1/cases", StringComparison.OrdinalIgnoreCase)
            || IsProjectDefectPath(path)
            || path.Contains("/candidate-decisions", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/candidates", StringComparison.OrdinalIgnoreCase)
            || path.Contains("/labels", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsProjectDefectPath(string path)
    {
        var parts = path.TrimEnd('/').Split('/');
        if (parts.Length is < 6 or > 8 || parts[0] != "" ||
            !parts[1].Equals("api", StringComparison.OrdinalIgnoreCase) ||
            !parts[2].Equals("v1", StringComparison.OrdinalIgnoreCase) ||
            !parts[3].Equals("projects", StringComparison.OrdinalIgnoreCase) ||
            !Guid.TryParse(parts[4], out _) ||
            !parts[5].Equals("defects", StringComparison.OrdinalIgnoreCase)) return false;
        if (parts.Length == 6) return true;
        if (!Guid.TryParse(parts[6], out _)) return false;
        return parts.Length == 7 || parts[7].Equals("assessments", StringComparison.OrdinalIgnoreCase) ||
            parts[7].Equals("verification-decisions", StringComparison.OrdinalIgnoreCase);
    }

    internal static void Configure(CookieAuthenticationOptions options)
    {
        options.Cookie.Name = CookieName;
        options.Cookie.HttpOnly = true;
        options.Cookie.SecurePolicy = CookieSecurePolicy.Always;
        options.Cookie.SameSite = SameSiteMode.Lax;
        options.Cookie.Path = "/";
        options.SlidingExpiration = false;
        options.ExpireTimeSpan = TimeSpan.FromHours(12);
        options.Events = new CookieAuthenticationEvents
        {
            OnValidatePrincipal = async context =>
            {
                var claims = context.Principal;
                if (!Guid.TryParse(claims?.FindFirstValue(JwtRegisteredClaimNames.Sub), out var userId) ||
                    !Guid.TryParse(claims?.FindFirstValue("sid"), out var sessionId) ||
                    !TryRole(claims?.FindFirstValue("role"), out var role))
                {
                    context.RejectPrincipal();
                    return;
                }
                var validator = context.HttpContext.RequestServices.GetRequiredService<AuthoritativeSessionValidator>();
                var result = await validator
                    .ValidateAsync(userId, sessionId, role, context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow(),
                        SessionTransport.Web, context.HttpContext.RequestAborted);
                if (result == AuthoritativeSessionValidation.MustChangePassword &&
                    PasswordChangeAllowed(context.Request.Method, context.Request.Path)) return;
                if (result == AuthoritativeSessionValidation.SessionRevoked &&
                    HttpMethods.IsPost(context.Request.Method) &&
                    context.Request.Path.Value?.EndsWith("/auth/web/logout", StringComparison.OrdinalIgnoreCase) == true &&
                    context.Request.Headers.TryGetValue("Idempotency-Key", out var key) &&
                    !string.IsNullOrWhiteSpace(key.ToString()) &&
                    await validator.HasCommittedReplayAsync(userId, "Logout", key.ToString().Trim(' '),
                        context.HttpContext.RequestAborted)) return;
                if (result != AuthoritativeSessionValidation.Success) context.RejectPrincipal();
            },
            OnRedirectToLogin = async context =>
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                var problem = new ProblemDetails
                {
                    Status = StatusCodes.Status401Unauthorized,
                    Title = "Unauthorized",
                    Detail = "Authentication is required or the supplied credential is no longer valid.",
                    Instance = context.Request.Path,
                    Type = "https://tools.ietf.org/html/rfc9110#section-15.5.2"
                };
                problem.Extensions["code"] = AuthenticationChallengeCodeAttribute.Resolve(context.HttpContext);
                problem.Extensions["correlationId"] = context.HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
                    ?? Guid.NewGuid().ToString();
                await context.Response.WriteAsJsonAsync(problem, options: null,
                    contentType: "application/problem+json", cancellationToken: context.HttpContext.RequestAborted);
            },
            OnRedirectToAccessDenied = context =>
            {
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                return Task.CompletedTask;
            }
        };
    }

    private static bool PasswordChangeAllowed(string method, PathString path)
    {
        var value = path.Value ?? "";
        if (HttpMethods.IsGet(method))
            return value.EndsWith("/me", StringComparison.OrdinalIgnoreCase) ||
                   value.EndsWith("/auth/web/session", StringComparison.OrdinalIgnoreCase) ||
                   value.EndsWith("/auth/web/csrf", StringComparison.OrdinalIgnoreCase);
        return HttpMethods.IsPost(method) &&
            (value.EndsWith("/auth/web/logout", StringComparison.OrdinalIgnoreCase) ||
             value.EndsWith("/auth/change-password", StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryRole(string? value, out UserRoleCode role)
    {
        try { role = UserRoleCodeExtensions.FromDbCode(value ?? ""); return role != UserRoleCode.Unknown; }
        catch (ArgumentOutOfRangeException) { role = UserRoleCode.Unknown; return false; }
    }
}
