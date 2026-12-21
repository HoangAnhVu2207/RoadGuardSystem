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
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Inspections;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}")]
public sealed class FieldDiscoveryController(IFieldDiscoveryService service) : ControllerBase
{
    [HttpPost("field-inspection-tasks/{taskId:guid}/observations")]
    [ProducesResponseType<FieldDiscoveryView>(StatusCodes.Status201Created)]
    public Task<IActionResult> CreateDraft(Guid projectId, Guid taskId, FieldDiscoveryDraftInput input, CancellationToken token)
        => Run((actor, role, key, _) => service.CreateDraftAsync(actor, role, projectId, taskId, input, key, token), projectId, true);

    [HttpPost("field-inspection-tasks/{taskId:guid}/observation-grants")]
    [ProducesResponseType<FieldDiscoveryGrantView>(StatusCodes.Status201Created)]
    public Task<IActionResult> CreateGrant(Guid projectId, Guid taskId, FieldDiscoveryGrantInput input, CancellationToken token)
        => Run((actor, role, key, _) => service.CreateGrantAsync(actor, role, projectId, taskId, input, key, token), projectId, true, taskId);

    [HttpPost("field-inspection-tasks/{taskId:guid}/observation-grants/{grantId:guid}/revoke")]
    [ProducesResponseType<FieldDiscoveryGrantView>(StatusCodes.Status200OK)]
    public Task<IActionResult> RevokeGrant(Guid projectId, Guid taskId, Guid grantId, FieldDiscoveryRevokeInput input, CancellationToken token)
        => Run((actor, role, key, version) => service.RevokeGrantAsync(actor, role, projectId, taskId, grantId, input, key, version, token), projectId, true);

    [HttpGet("field-inspection-tasks/{taskId:guid}/observation-grants")]
    [ProducesResponseType<FieldDiscoveryGrantView[]>(StatusCodes.Status200OK)]
    public Task<IActionResult> ListGrants(Guid projectId, Guid taskId, CancellationToken token)
        => Run((actor, role, _, _) => service.ListGrantsAsync(actor, role, projectId, taskId, token), projectId, false);

    [HttpPost("field-observations/{observationId:guid}/submissions")]
    [ProducesResponseType<FieldDiscoveryView>(StatusCodes.Status201Created)]
    public Task<IActionResult> Submit(Guid projectId, Guid observationId, FieldDiscoverySubmitInput input, CancellationToken token)
        => Run((actor, role, key, version) => service.SubmitAsync(actor, role, projectId, observationId, input, key, version, token), projectId, true);

    [HttpPost("field-observations/{observationId:guid}/decisions")]
    [ProducesResponseType<FieldDiscoveryView>(StatusCodes.Status201Created)]
    public Task<IActionResult> Decide(Guid projectId, Guid observationId, FieldDiscoveryDecisionInput input, CancellationToken token)
        => Run((actor, role, key, version) => service.DecideAsync(actor, role, projectId, observationId, input, key, version, token), projectId, true);

    [HttpGet("field-observations")]
    [ProducesResponseType<FieldDiscoveryPage>(StatusCodes.Status200OK)]
    public Task<IActionResult> List(Guid projectId, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50,
        [FromQuery] string? state = null, CancellationToken token = default)
        => Run((actor, role, _, _) => service.ReadAsync(actor, role, projectId, null, afterId, limit, state, token), projectId, false);

    [HttpGet("field-observations/{observationId:guid}")]
    [ProducesResponseType<FieldDiscoveryView>(StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid projectId, Guid observationId, CancellationToken token)
        => Run((actor, role, _, _) => service.ReadAsync(actor, role, projectId, observationId, null, 1, null, token), projectId, false);

    private async Task<IActionResult> Run(
        Func<Guid, UserRoleCode, string?, string?, Task<RepairWorkflowResult>> execute,
        Guid projectId, bool mutation, Guid? grantTaskId = null)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return Error(StatusCodes.Status401Unauthorized, "unauthorized");

        string? key = null;
        string? version = null;
        if (mutation)
        {
            var keys = Request.Headers["Idempotency-Key"];
            var versions = Request.Headers.IfMatch;
            if (keys.Count > 1 || versions.Count > 1) return Error(StatusCodes.Status400BadRequest, "validation_error");
            key = keys.Count == 1 ? keys[0] : null;
            version = versions.Count == 1 ? versions[0] : null;
        }

        var result = await execute(actor, role, key, version);
        if (result.Status >= 400) return Error(result.Status, result.Code ?? "validation_error");
        if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
        if (result.Replayed) Response.Headers["Idempotency-Replayed"] = "true";
        if (result.Status == StatusCodes.Status201Created)
        {
            if (grantTaskId is { } task)
                Response.Headers.Location = $"/api/v1/projects/{projectId:D}/field-inspection-tasks/{task:D}/observation-grants";
            else if (result.Value is FieldDiscoveryView observation)
                Response.Headers.Location = $"/api/v1/projects/{projectId:D}/field-observations/{observation.Id:D}";
            else if (result.Value is JsonElement { ValueKind: JsonValueKind.Object } value &&
                value.TryGetProperty("id", out var id) && id.TryGetGuid(out var observationId))
                Response.Headers.Location = $"/api/v1/projects/{projectId:D}/field-observations/{observationId:D}";
        }
        return StatusCode(result.Status, result.Value);
    }

    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = code, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] =
            HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
