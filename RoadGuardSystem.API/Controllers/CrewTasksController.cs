using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.BusinessObjects.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Inspections;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[AuthenticationChallengeCode("unauthenticated")]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}/crew-tasks")]
public sealed partial class CrewTasksController(IFieldInspectionWorkflowService service) : ControllerBase
{
    [HttpGet("~/api/v{version:apiVersion}/me/crew-tasks")]
    public Task<IActionResult> Inbox(CancellationToken token, [FromQuery] string? cursor = null, [FromQuery] int limit = 50,
        [FromQuery] string? search = null) =>
        Run(CrewTaskAction.Inbox, null, null, new CrewTaskListQuery(null, cursor, limit, Search: search), token);

    [HttpGet]
    public Task<IActionResult> List(Guid projectId, [FromQuery] Guid routeId, CancellationToken token,
        [FromQuery] string? cursor = null, [FromQuery] int limit = 50, [FromQuery] Guid? crewId = null,
        [FromQuery] string? search = null)
    {
        if (Request.Query.TryGetValue("crewId", out var values) && (values.Count != 1 || crewId is null))
            return Task.FromResult<IActionResult>(Error(400, "validation_error"));
        return Run(CrewTaskAction.List, projectId, null, new CrewTaskListQuery(routeId, cursor, limit, crewId, search), token);
    }

    [HttpGet("{taskId:guid}")]
    public Task<IActionResult> Get(Guid projectId, Guid taskId, CancellationToken token) =>
        Run(CrewTaskAction.Get, projectId, taskId, null, token);

    [HttpPost]
    public Task<IActionResult> Create(Guid projectId, CrewTaskDraftInput input, CancellationToken token) =>
        Run(CrewTaskAction.Create, projectId, null, input, token);

    [HttpPost("{taskId:guid}/assign")]
    public Task<IActionResult> Assign(Guid projectId, Guid taskId, CrewTaskAssignInput input, CancellationToken token) =>
        Run(CrewTaskAction.Assign, projectId, taskId, input, token);

    [HttpPost("{taskId:guid}/reassign")]
    public Task<IActionResult> Reassign(Guid projectId, Guid taskId, CrewTaskReassignInput input, CancellationToken token) =>
        Run(CrewTaskAction.Reassign, projectId, taskId, input, token);

    [HttpPost("{taskId:guid}/accept")]
    public async Task<IActionResult> Accept(Guid projectId, Guid taskId, CrewTaskAcceptInput input, CancellationToken token)
    {
        var ticket = ReadPreparation(projectId, taskId, input.PreparationToken);
        if (input.PreparationToken is not null && (ticket is null || !ValidReceipts(ticket, input)))
            return Error(409, "preparation_invalid");
        var result = await Execute(CrewTaskAction.Accept, projectId, taskId, input, token, ticket?.Scope);
        if (result.Code is not null) return Error(result.Status, result.Code);
        SetCrewHeaders(result);
        var value = CrewResponseFields(result);
        if (ticket is not null) value["activationKey"] = ticket.Key;
        return Ok(value);
    }

    [HttpPost("{taskId:guid}/decline")]
    public Task<IActionResult> Decline(Guid projectId, Guid taskId, CrewTaskDeclineInput input, CancellationToken token) =>
        Run(CrewTaskAction.Decline, projectId, taskId, input, token);

    [HttpPost("{taskId:guid}/deadline")]
    public Task<IActionResult> Deadline(Guid projectId, Guid taskId, CrewTaskDeadlineInput input, CancellationToken token) =>
        Run(CrewTaskAction.Deadline, projectId, taskId, input, token);

    [HttpGet("{taskId:guid}/bundle")]
    public async Task<IActionResult> Bundle(Guid projectId, Guid taskId, [FromQuery] Guid assignmentId,
        [FromQuery] Guid? deviceId, CancellationToken token)
    {
        var result = await Execute(CrewTaskAction.Bundle, projectId, taskId, new CrewBundleQuery(assignmentId, deviceId), token);
        if (result.Code is not null) return Error(result.Status, result.Code);
        SetCrewHeaders(result);
        if (result.Preparation is null) return Ok(result.Value);
        var value = CrewResponseFields(result);
        value["preparationToken"] = IssuePreparation(projectId, taskId, result.Preparation);
        return Ok(value);
    }

    [HttpGet("{taskId:guid}/evidence/{fileId:guid}")]
    public async Task<IActionResult> Evidence(Guid projectId, Guid taskId, Guid fileId,
        [FromServices] IDataProtectionProvider protection, [FromServices] TimeProvider clock, CancellationToken token)
    {
        if (!TryPreparationHeader(projectId, taskId, out var ticket)) return Error(409, "preparation_invalid");
        var response = await Execute(CrewTaskAction.Evidence, projectId, taskId, fileId, token, ticket?.Scope);
        if (response.Code is not null) return Error(response.Status, response.Code);
        var file = (CrewTaskEvidenceContent)response.Value!;
        var expiresAt = clock.GetUtcNow().AddMinutes(10);
        var proof = EvidenceProtector(protection).Protect(EvidenceIdentity(projectId, taskId, fileId, ticket), expiresAt);
        var contentUrl = Url.RouteUrl("CrewTaskEvidenceContent", new { version = "1", projectId, taskId, fileId, proof });
        return Ok(new { ContentUrl = contentUrl, ExpiresAt = expiresAt, file.MediaType, file.ChecksumSha256 });
    }

    [HttpGet("{taskId:guid}/evidence/{fileId:guid}/content", Name = "CrewTaskEvidenceContent")]
    public async Task<IActionResult> EvidenceContent(Guid projectId, Guid taskId, Guid fileId, [FromQuery] string proof,
        [FromServices] IDataProtectionProvider protection,
        [FromServices] IUploadObjectStorage uploads, CancellationToken token)
    {
        if (!TryPreparationHeader(projectId, taskId, out var ticket)) return Error(409, "preparation_invalid");
        try
        {
            if (EvidenceProtector(protection).Unprotect(proof) != EvidenceIdentity(projectId, taskId, fileId, ticket))
                return Error(404, "not_found");
        }
        catch (System.Security.Cryptography.CryptographicException) { return Error(404, "not_found"); }
        var response = await Execute(CrewTaskAction.Evidence, projectId, taskId, fileId, token, ticket?.Scope);
        if (response.Code is not null) return Error(response.Status, response.Code);
        var file = (CrewTaskEvidenceContent)response.Value!;
        var content = file.IsFrame
            ? (await HttpContext.RequestServices.GetRequiredService<IAnh02ArtifactStore>().OpenReadAsync(file.StorageUri, token)).Content
            : file.StorageUri == $"uploads/{fileId:N}"
                ? await uploads.OpenReadAsync(file.StorageUri, token)
                : await HttpContext.RequestServices.GetRequiredService<IFileContentStore>().OpenReadAsync(file.StorageUri, token);
        if (ticket is null) return File(content, file.MediaType);
        await using (content)
            return await EncryptPreparedEvidenceAsync(fileId, file, content, ticket, token);
    }

    private static ITimeLimitedDataProtector EvidenceProtector(IDataProtectionProvider protection) =>
        protection.CreateProtector("RoadGuard.CrewTasks.Evidence.v1").ToTimeLimitedDataProtector();

    private string EvidenceIdentity(Guid projectId, Guid taskId, Guid fileId, PreparationTicket? ticket) =>
        $"{User.FindFirstValue(JwtRegisteredClaimNames.Sub)}:{projectId:D}:{taskId:D}:{fileId:D}" +
        (ticket is null ? "" : $":{ticket.Id:D}");

    private async Task<IActionResult> Run(CrewTaskAction action, Guid? project, Guid? task, object? input, CancellationToken token)
    {
        var result = await Execute(action, project, task, input, token);
        if (result.Code is not null) return Error(result.Status, result.Code, result.HeldByTaskId, result.Issues, result.HeldByTaskCode);
        SetCrewHeaders(result);
        if (action == CrewTaskAction.Create && result.ResourceId is { } id)
            Response.Headers.Location = $"/api/v1/projects/{project:D}/crew-tasks/{id:D}";
        return StatusCode(result.Status, result.Value);
    }

    private async Task<CrewTaskResponse> Execute(CrewTaskAction action, Guid? project, Guid? task, object? input,
        CancellationToken token, CrewPreparation? preparation = null)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return new(401, "unauthenticated");
        if (Request.Headers["Idempotency-Key"].Count > 1 || Request.Headers.IfMatch.Count > 1)
            return new(400, "validation_error");
        return await service.ExecuteCrewTaskAsync(new(actor, role, project, task, action, input,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), Request.Headers.IfMatch.FirstOrDefault(), preparation), token);
    }

    private ObjectResult Error(int status, string code, Guid? heldByTaskId = null, CrewTaskIssue[]? issues = null, string? heldByTaskCode = null)
    {
        Response.Headers.CacheControl = "private, no-store";
        var details = new ProblemDetails { Status = status, Title = "Crew task request failed", Instance = Request.Path };
        details.Extensions["code"] = code;
        if (issues is { Length: > 0 }) details.Extensions["issues"] = issues;
        if (heldByTaskCode is not null) details.Extensions["heldByTaskCode"] = heldByTaskCode;
        if (heldByTaskId.HasValue) details.Extensions["heldByTaskId"] = heldByTaskId.Value;
        details.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
            ?? Guid.NewGuid().ToString();
        return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
