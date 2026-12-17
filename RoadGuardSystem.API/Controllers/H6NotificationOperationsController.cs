using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Messaging;
using RoadGuardSystem.Services.Messaging;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[Route("api/v{version:apiVersion}")]
public sealed class H6NotificationOperationsController(H6NotificationReadService service) : ControllerBase
{
    [HttpGet("notifications/operations", Name = "ListOperationsNotifications")]
    [ProducesResponseType<NotificationPageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> SearchInbox([FromQuery] Guid? projectId, [FromQuery] bool? read,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, [FromQuery] string? search,
        [FromQuery] string? cursor, [FromQuery] int limit = 25, [FromQuery] string? sort = null, CancellationToken token = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var result = await service.SearchInboxAsync(actor, role, projectId, read, from, to, search, cursor, limit, token, sort);
        return result.Status switch
        {
            NotificationServiceStatus.Success => Ok(result.Page),
            NotificationServiceStatus.Unauthorized => Error(401, "unauthorized"),
            NotificationServiceStatus.Forbidden => Error(403, "access_forbidden"),
            _ => Error(400, "validation_error")
        };
    }

    [HttpPost("notifications/read-batch")]
    [ProducesResponseType<MarkNotificationsReadResponse>(200)]
    public async Task<IActionResult> MarkManyRead(MarkNotificationsReadRequest input,
        [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        if (Request.Headers["Idempotency-Key"].Count != 1 || string.IsNullOrWhiteSpace(key)) return Error(428, "precondition_required");
        var result = await service.MarkManyReadAsync(actor, role, input, key, token);
        return result.Code is not null ? Error(result.Status, result.Code) : Ok(new MarkNotificationsReadResponse(result.Updated, result.HasMore, result.Through, result.SnapshotVersion!));
    }
    [HttpGet("projects/{projectId:guid}/weekly-digests/{digestId:guid}")]
    public async Task<IActionResult> WeeklyDigest(Guid projectId, Guid digestId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var value = await service.WeeklyDigestAsync(actor, role, projectId, digestId, token);
        return value is null ? Error(404, "notification_not_found") : Ok(value);
    }
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    [HttpGet("notifications/{notificationId:guid}/scope")]
    public async Task<IActionResult> Scope(Guid notificationId, CancellationToken cancellationToken)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var scope = await service.ScopeAsync(actor, role, notificationId, cancellationToken);
        return scope is null ? Error(404, "notification_not_found") : Ok(scope);
    }

    [HttpGet("projects/{projectId:guid}/clocks")]
    public async Task<IActionResult> Clocks(Guid projectId, [FromQuery] string? cursor,
        [FromQuery] int? limit, CancellationToken cancellationToken)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        if (limit is < 1 or > 100 || cursor?.Length > 1024) return Error(400, "validation_error");
        H6ClockCursor? parsed = null;
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            try { parsed = JsonSerializer.Deserialize<H6ClockCursor>(cursor, Json); }
            catch (JsonException) { return Error(400, "validation_error"); }
            if (parsed is null) return Error(400, "validation_error");
        }
        var page = await service.ClocksPageAsync(actor, role, projectId, parsed, limit ?? 25, cancellationToken);
        return page.Status switch
        {
            "READY" => Ok(page),
            "DENIED" => Error(403, "project_access_denied"),
            "CURSOR_STALE" => Error(409, "cursor_stale"),
            _ => Error(400, "validation_error")
        };
    }

    private bool Actor(out Guid actor, out UserRoleCode role)
    {
        role = default;
        return Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out actor) &&
            ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out role);
    }

    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = "Notification request failed", Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
