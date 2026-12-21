using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Services.Inspections;
namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, RoadGuardSystem.API.Authentication.WebCookieEligible]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}/defect-groups")]
public sealed class DefectGroupsController(IDefectGroupService service) : ControllerBase
{
    [HttpPost]
    public Task<IActionResult> Create(Guid projectId, DefectGroupCreateInput input, CancellationToken cancellationToken)
        => Run(projectId, null, null, "create", input, cancellationToken);
    [HttpGet]
    public Task<IActionResult> List(Guid projectId, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        => Run(projectId, null, null, "list", new DefectGroupListInput(afterId, limit), cancellationToken);
    [HttpGet("{groupId:guid}")]
    public Task<IActionResult> Get(Guid projectId, Guid groupId, CancellationToken cancellationToken)
        => Run(projectId, groupId, null, "get", null, cancellationToken);
    [HttpPost("{groupId:guid}/members")]
    public Task<IActionResult> Add(Guid projectId, Guid groupId, DefectGroupMembersInput input, CancellationToken cancellationToken)
        => Run(projectId, groupId, null, "add", input, cancellationToken);
    [HttpPost("{groupId:guid}/members/{defectId:guid}/remove")]
    public Task<IActionResult> Remove(Guid projectId, Guid groupId, Guid defectId, DefectGroupReasonInput input, CancellationToken cancellationToken)
        => Run(projectId, groupId, defectId, "remove", input, cancellationToken);
    [HttpPost("{groupId:guid}/close")]
    public Task<IActionResult> Close(Guid projectId, Guid groupId, DefectGroupReasonInput input, CancellationToken cancellationToken)
        => Run(projectId, groupId, null, "close", input, cancellationToken);
    [HttpGet("{groupId:guid}/history")]
    public Task<IActionResult> History(Guid projectId, Guid groupId, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        => Run(projectId, groupId, null, "history", new DefectGroupListInput(afterId, limit), cancellationToken);
    [HttpPost("{groupId:guid}/measurement-batches/preview")]
    public Task<IActionResult> Preview(Guid projectId, Guid groupId, MeasurementBatchInput input, CancellationToken cancellationToken)
        => Run(projectId, groupId, null, "preview", input, cancellationToken);
    [HttpPost("{groupId:guid}/measurement-batches")]
    public Task<IActionResult> Dispatch(Guid projectId, Guid groupId, MeasurementBatchInput input, CancellationToken cancellationToken)
        => Run(projectId, groupId, null, "dispatch", input, cancellationToken);
    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/measurement-batches")]
    public Task<IActionResult> Batches(Guid projectId, [FromQuery] Guid? groupId = null, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        => Run(projectId, null, null, "batches", new DefectGroupListInput(afterId, limit, groupId), cancellationToken);
    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/measurement-batches/{batchId:guid}")]
    public Task<IActionResult> Batch(Guid projectId, Guid batchId, CancellationToken cancellationToken)
        => Run(projectId, null, batchId, "batch", null, cancellationToken);
    [HttpGet("/api/v{version:apiVersion}/projects/{projectId:guid}/measurement-batches/{batchId:guid}/history")]
    public Task<IActionResult> BatchHistory(Guid projectId, Guid batchId, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50, CancellationToken cancellationToken = default)
        => Run(projectId, null, batchId, "batch-history", new DefectGroupListInput(afterId, limit), cancellationToken);

    private async Task<IActionResult> Run(Guid project, Guid? group, Guid? resource, string action, object? input, CancellationToken token)
    {
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"];
        var versions = Request.Headers.IfMatch;
        var etag = versions.ToString();
        if (keys.Count > 1 || versions.Count > 1 || etag.Length > 0 &&
            (etag.Length < 3 || etag[0] != '"' || etag[^1] != '"' || etag.Contains(',') || etag.Contains('*')))
            return Error(400, "validation_error");
        var result = await service.ExecuteAsync(new(actor, role, project, group, resource, action, input,
            keys.Count == 1 ? keys[0] : null, etag.Length == 0 ? null : etag[1..^1]), token);
        Response.Headers.CacheControl = "no-store";
        if (result.Status >= 400) return Error(result.Status, result.Code ?? "validation_error", result.Value);
        if (result.Version is not null) Response.Headers.ETag = "\"" + result.Version + "\"";
        Response.Headers["Idempotency-Replayed"] = result.Replayed ? "true" : "false";
        return StatusCode(result.Status, result.Value);
    }
    private ObjectResult Error(int status, string code, object? details = null)
    {
        var problem = new ProblemDetails { Status = status, Title = code };
        problem.Extensions["code"] = code;
        if (details is not null) problem.Extensions["details"] = details;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? HttpContext.TraceIdentifier;
        return new(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
