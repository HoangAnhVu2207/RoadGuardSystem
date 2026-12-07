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
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Repairs;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}/repair-packages/{packageId:guid}/items/{itemId:guid}/tasks/{taskId:guid}/late-claims")]
public sealed class RepairLateClaimsController(IRepairLateClaimService service) : ControllerBase
{
    [HttpPost]
    [ProducesResponseType<RepairLateClaimView>(StatusCodes.Status201Created)]
    public Task<IActionResult> Create(Guid projectId, Guid packageId, Guid itemId, Guid taskId, RepairLateClaimCreateInput input, CancellationToken token)
        => Run(projectId, packageId, itemId, taskId, true, (scope, key, _) => service.CreateAsync(scope, input, key, token));
    [HttpPost("{claimId:guid}/submissions")]
    [ProducesResponseType<RepairLateClaimView>(StatusCodes.Status201Created)]
    public Task<IActionResult> Submit(Guid projectId, Guid packageId, Guid itemId, Guid taskId, Guid claimId, RepairLateClaimSubmitInput input, CancellationToken token)
        => Run(projectId, packageId, itemId, taskId, true, (scope, key, version) => service.SubmitAsync(scope, claimId, input, key, version, token));
    [HttpPost("{claimId:guid}/decisions")]
    [ProducesResponseType<RepairLateClaimView>(StatusCodes.Status201Created)]
    public Task<IActionResult> Decide(Guid projectId, Guid packageId, Guid itemId, Guid taskId, Guid claimId, RepairLateClaimDecisionInput input, CancellationToken token)
        => Run(projectId, packageId, itemId, taskId, true, (scope, key, version) => service.DecideAsync(scope, claimId, input, key, version, token));
    [HttpGet]
    [ProducesResponseType<RepairLateClaimPage>(StatusCodes.Status200OK)]
    public Task<IActionResult> List(Guid projectId, Guid packageId, Guid itemId, Guid taskId, [FromQuery] Guid? afterId = null,
        [FromQuery] int limit = 50, [FromQuery] string? state = null, CancellationToken token = default)
        => Run(projectId, packageId, itemId, taskId, false, (scope, _, __) => service.ReadAsync(scope, null, afterId, limit, state, token));
    [HttpGet("{claimId:guid}")]
    [ProducesResponseType<RepairLateClaimView>(StatusCodes.Status200OK)]
    public Task<IActionResult> Get(Guid projectId, Guid packageId, Guid itemId, Guid taskId, Guid claimId, CancellationToken token)
        => Run(projectId, packageId, itemId, taskId, false, (scope, _, __) => service.ReadAsync(scope, claimId, null, 1, null, token));

    private async Task<IActionResult> Run(
        Guid projectId, Guid packageId, Guid itemId, Guid taskId, bool mutation,
        Func<RepairLateClaimScope, string?, string?, Task<RepairWorkflowResult>> execute)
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

        var result = await execute(new(actor, role, projectId, packageId, itemId, taskId), key, version);
        if (result.Status >= 400) return Error(result.Status, result.Code ?? "validation_error");
        if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
        if (result.Replayed) Response.Headers["Idempotency-Replayed"] = "true";
        if (result.Status == StatusCodes.Status201Created && result.Value is JsonElement value && value.TryGetProperty("id", out var id))
            Response.Headers.Location = $"/api/v1/projects/{projectId:D}/repair-packages/{packageId:D}/items/{itemId:D}/tasks/{taskId:D}/late-claims/{id.GetGuid():D}";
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
