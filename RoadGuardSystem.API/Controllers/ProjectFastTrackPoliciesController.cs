using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.BusinessObjects.Repairs;
using RoadGuardSystem.DTOs.Repairs;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Repairs;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[AuthenticationChallengeCode("unauthenticated")]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}/fast-track-policies")]
public sealed class ProjectFastTrackPoliciesController(IRepairPolicyService service) : ControllerBase
{
    [HttpGet("current")]
    [ProducesResponseType<ProjectFastTrackPolicyCurrent>(200)]
    public Task<IActionResult> Current(Guid projectId, CancellationToken token) =>
        Execute(projectId, ProjectFastTrackPolicyAction.Current, null, null, null, token);

    [HttpPost("drafts")]
    [ProducesResponseType<ProjectFastTrackPolicyDraftCreated>(201)]
    public Task<IActionResult> CreateDraft(Guid projectId, ProjectFastTrackPolicyDraftRequest input, CancellationToken token) =>
        Execute(projectId, ProjectFastTrackPolicyAction.CreateDraft, null, input, null, token);

    [HttpGet("drafts/{draftId:guid}")]
    [ProducesResponseType<ProjectFastTrackPolicyDraft>(200)]
    public Task<IActionResult> ReadDraft(Guid projectId, Guid draftId, CancellationToken token) =>
        Execute(projectId, ProjectFastTrackPolicyAction.ReadDraft, draftId, null, null, token);

    [HttpPost("drafts/{draftId:guid}/publish")]
    [ProducesResponseType<ProjectFastTrackPolicyPublished>(201)]
    public Task<IActionResult> Publish(Guid projectId, Guid draftId, ProjectFastTrackPolicyPublishRequest input,
        CancellationToken token) =>
        Execute(projectId, ProjectFastTrackPolicyAction.Publish, draftId, null, input, token);

    [HttpGet("revisions/{revisionId:guid}")]
    [ProducesResponseType<ProjectFastTrackPolicyRevision>(200)]
    public Task<IActionResult> ReadRevision(Guid projectId, Guid revisionId, CancellationToken token) =>
        Execute(projectId, ProjectFastTrackPolicyAction.ReadRevision, revisionId, null, null, token);

    private async Task<IActionResult> Execute(Guid projectId, ProjectFastTrackPolicyAction action, Guid? resourceId,
        ProjectFastTrackPolicyDraftRequest? draft, ProjectFastTrackPolicyPublishRequest? publication, CancellationToken token)
    {
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return Error(401, "unauthenticated");
        if (Request.Headers["Idempotency-Key"].Count > 1 || Request.Headers.IfMatch.Count > 1)
            return Error(400, "validation_error");

        var definition = draft is null ? null : new ProjectFastTrackPolicyDefinition(draft.BaseRevisionId, draft.Rules,
            draft.Methods, draft.ValidUntil);
        var publish = publication is null ? null : new ProjectFastTrackPolicyPublication(publication.BaseRevisionId, publication.Reason);
        var result = await service.ExecuteProjectPolicyAsync(new(actor, role, projectId, action, resourceId, definition, publish,
            Request.Headers["Idempotency-Key"].FirstOrDefault(), Request.Headers.IfMatch.FirstOrDefault()), token);
        if (result.Code is not null) return Error(result.Status, result.Code);
        if (result.Version is { } version) Response.Headers.ETag = $"\"{version}\"";
        return StatusCode(result.Status, result.Value);
    }

    private ObjectResult Error(int status, string code)
    {
        var details = new ProblemDetails { Status = status, Title = "Fast Track policy request failed", Instance = Request.Path };
        details.Extensions["code"] = code;
        details.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
            ?? Guid.NewGuid().ToString();
        return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}

