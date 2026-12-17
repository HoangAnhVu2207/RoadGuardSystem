using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Devices;
using RoadGuardSystem.Repositories.Devices;
using RoadGuardSystem.Services.Implementations.Devices;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize]
[Route("api/v{version:apiVersion}/drones")]
public sealed class DronesController(DroneRegistryService service, IDataProtectionProvider protection) : ControllerBase
{
    [HttpGet, WebCookieEligible]
    [ProducesResponseType<DroneRegistryPageDto>(200)]
    public async Task<IActionResult> List(CancellationToken token, [FromQuery] string? status = null, [FromQuery] int limit = 25, [FromQuery] string? cursor = null,
        [FromQuery] string? sort = null, [FromQuery] string? search = null)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        if (role != UserRoleCode.Supervisor) return Error(403, "access_forbidden");
        search = search?.Trim();
        if (search?.Length > 255 || sort is not (null or "serialNoAsc" or "serialNoDesc" or "modelAsc" or "modelDesc") ||
            Request.Query.ContainsKey("status") && status is null || limit is < 1 or > 100 || status is not (null or "ACTIVE" or "MAINTENANCE" or "RETIRED") ||
            Request.Query.Any(q => q.Key is not ("status" or "limit" or "cursor" or "sort" or "search") || q.Value.Count != 1) || Request.Query.ContainsKey("cursor") && string.IsNullOrEmpty(cursor)) return Error(400, "validation_error");
        var protector = protection.CreateProtector("RoadGuard.DroneRegistry.v1", actor.ToString("D"), status ?? "ALL");
        if (sort != null || search != null)
            protector = protector.CreateProtector(System.Text.Json.JsonSerializer.Serialize(new { sort, search }));
        Guid? after = null;
        if (cursor is not null)
        {
            if (cursor.Length > 4096) return Error(400, "validation_error");
            try { if (!Guid.TryParseExact(protector.Unprotect(cursor), "D", out var value) || value == Guid.Empty) return Error(400, "validation_error"); after = value; }
            catch (CryptographicException) { return Error(400, "validation_error"); }
        }
        var result = await service.ReadAsync(actor, role, null, status, after, limit + 1, token, sort, search);
        if (result.Code is not null) return Render(result);
        var rows = result.Items!;
        Response.Headers.CacheControl = "private, no-store";
        return Ok(new DroneRegistryPageDto(rows.Take(limit).Select(Dto).ToArray(), rows.Length > limit ? protector.Protect(rows[limit - 1].Id.ToString("D")) : null));
    }

    [HttpGet("{droneId:guid}"), WebCookieEligible]
    [ProducesResponseType<DroneRegistryDto>(200)]
    public async Task<IActionResult> Detail(Guid droneId, CancellationToken token)
        => Actor(out var actor, out var role) ? Render(await service.ReadAsync(actor, role, droneId, null, null, 1, token)) : Error(401, "auth_unauthorized");

    [HttpPost, WebCookieEligible]
    [ProducesResponseType<DroneRegistryDto>(201), ProducesResponseType<DroneRegistryDto>(200)]
    public Task<IActionResult> Create(CreateDroneDto input, [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken token)
        => Write(null, input.SerialNo, input.Model, input.Status, input.ChecklistVersion, input.Reason, key, null, true, true, true, token);

    [HttpPatch("{droneId:guid}"), WebCookieEligible]
    [ProducesResponseType<DroneRegistryDto>(200)]
    public Task<IActionResult> Update(Guid droneId, UpdateDroneDto input, [FromHeader(Name = "Idempotency-Key")] string? key,
        [FromHeader(Name = "If-Match")] string? etag, CancellationToken token)
        => Write(droneId, null, input.Model, input.Status, input.ChecklistVersion, input.Reason, key, etag, input.ModelSpecified, input.StatusSpecified, input.ChecklistVersionSpecified, token);

    private async Task<IActionResult> Write(Guid? id, string? serial, string? model, string? status, string? checklist, string? reason, string? key, string? etag, bool modelSpecified, bool statusSpecified, bool checklistSpecified, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        if (Request.Headers["Idempotency-Key"].Count > 1 || Request.Headers.IfMatch.Count > 1) return Error(400, "validation_error");
        Guid? correlation = Guid.TryParse(HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString(), out var value) ? value : null;
        var result = await service.WriteAsync(actor, role, id, serial, model, status, checklist, reason, key, etag, modelSpecified, statusSpecified, checklistSpecified, correlation, token);
        if (id is null && result.Status is 200 or 201 && result.Item is { } item) Response.Headers.Location = $"/api/v1/drones/{item.Id}";
        return Render(result);
    }
    private IActionResult Render(DroneRegistryResult result)
    {
        if (result.Code is { } code) return Error(result.Status, code);
        Response.Headers.CacheControl = "private, no-store";
        if (result.Item is { } item) { Response.Headers.ETag = $"\"{item.Version}\""; return StatusCode(result.Status, Dto(item)); }
        return Ok(result.Items?.Select(Dto));
    }
    private static DroneRegistryDto Dto(DroneRegistryFact x) => new(x.Id, x.SerialNo, x.Model, x.Status, x.ChecklistVersion, x.Version);
    private bool Actor(out Guid actor, out UserRoleCode role)
    {
        role = UserRoleCode.Unknown;
        return Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out actor) && ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out role);
    }
    private ObjectResult Error(int status, string code)
    {
        Response.Headers.CacheControl = "private, no-store";
        var problem = new ProblemDetails { Status = status, Title = "Drone registry request failed", Instance = Request.Path };
        problem.Extensions["code"] = code; problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey];
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
