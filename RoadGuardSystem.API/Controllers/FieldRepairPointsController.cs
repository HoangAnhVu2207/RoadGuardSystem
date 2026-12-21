using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Inspections;
using RoadGuardSystem.Repositories.Inspections;
using RoadGuardSystem.Repositories.Repairs;
using RoadGuardSystem.Services.Inspections;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}")]
public sealed class FieldRepairPointsController(IFieldRepairPointService service) : ControllerBase
{
    [HttpGet("field-repair-points/{pointId:guid}/history")]
    [ProducesResponseType<FieldPointHistoryView>(200)]
    public async Task<IActionResult> History(Guid projectId, Guid pointId, CancellationToken token, [FromQuery] Guid? afterEntryId = null)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        return Map(projectId, await service.HistoryAsync(actor, role, projectId, pointId, afterEntryId, token));
    }
    [HttpGet("field-inspection-tasks/{taskId:guid}/point-execution-grants")]
    [ProducesResponseType<FieldPointGrantView[]>(200)]
    public async Task<IActionResult> Grants(Guid projectId, Guid taskId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        return Map(projectId, await service.ListGrantsAsync(actor, role, projectId, taskId, token));
    }
    [HttpPost("field-inspection-tasks/{taskId:guid}/point-execution-grants")]
    [ProducesResponseType<FieldPointGrantView>(201)]
    public async Task<IActionResult> Grant(Guid projectId, Guid taskId, FieldDiscoveryGrantInput input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.GrantAsync(actor, role, projectId, taskId, input,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }
    [HttpPost("field-repair-points/{pointId:guid}/source-corrections")]
    [ProducesResponseType<FieldDiscoveryView>(201)]
    public async Task<IActionResult> CorrectSource(Guid projectId, Guid pointId, FieldPointSourceCorrectionInput input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.CorrectSourceAsync(actor, role, projectId, pointId, input,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }

    [HttpPost("field-policy-sets")]
    [ProducesResponseType<FieldPolicySetView>(201)]
    public async Task<IActionResult> PublishPolicySet(Guid projectId, FieldPolicySetPublishInput input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.PublishPolicySetAsync(actor, role, projectId, input, keys.Count == 1 ? keys[0] : null, token));
    }
    [HttpGet("field-policy-sets")]
    [ProducesResponseType<FieldPolicySetPage>(200)]
    public async Task<IActionResult> PolicySets(Guid projectId, CancellationToken token, [FromQuery] string? state = null,
        [FromQuery] string? search = null, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 50)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        return Map(projectId, await service.ListPolicySetsAsync(actor, role, projectId, state, search, afterId, limit, token));
    }
    [HttpGet("field-policy-sets/{setId:guid}")]
    [ProducesResponseType<FieldPolicySetView>(200)]
    public async Task<IActionResult> PolicySet(Guid projectId, Guid setId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        return Map(projectId, await service.ReadPolicySetAsync(actor, role, projectId, setId, token));
    }
    [HttpPost("field-policy-sets/{setId:guid}/revocations")]
    [ProducesResponseType<FieldPolicySetView>(201)]
    public async Task<IActionResult> RevokePolicySet(Guid projectId, Guid setId, FieldPolicySetRevokeInput input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.RevokePolicySetAsync(actor, role, projectId, setId, input,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }
    [HttpPost("field-repair-points/{pointId:guid}/normal-referrals")]
    public Task<IActionResult> NormalReferral(Guid projectId, Guid pointId, FieldPolicyNormalReferralInput input, CancellationToken token)
        => Execute(projectId, pointId, new("normal-referral", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/measurement-reviews")]
    public Task<IActionResult> MeasurementReview(Guid projectId, Guid pointId, FieldPolicyMeasurementReviewInput input, CancellationToken token)
        => Execute(projectId, pointId, new("measurement-review", input.OriginId, input), token);

    [HttpPost("field-repair-points/{pointId:guid}/assessments")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Assess(Guid projectId, Guid pointId, FieldPointAssessmentRequest input, CancellationToken token)
        => Execute(projectId, pointId, new("assess", input.OriginId,
            input.PolicyFacts is not null && input.Source is null
                ? new FieldPolicyPointAssessmentInput(input.OriginId, input.PolicyFacts, input.Photos)
                : input.PolicyFacts is null && input.Source is not null
                    ? new FieldPointAssessmentInput(input.OriginId, input.Source, input.Photos)
                    : (object)input), token);
    [HttpPost("field-repair-points/{pointId:guid}/starts")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Start(Guid projectId, Guid pointId, FieldPointExecutionInput input, CancellationToken token)
        => Execute(projectId, pointId, new("start", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/finishes")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Finish(Guid projectId, Guid pointId, FieldPointExecutionInput input, CancellationToken token)
        => Execute(projectId, pointId, new("finish", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/submissions")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Submit(Guid projectId, Guid pointId, FieldPointResultInput input, CancellationToken token)
        => Execute(projectId, pointId, new("submit", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/reviews")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Review(Guid projectId, Guid pointId, FieldPointReviewInput input, CancellationToken token)
        => Execute(projectId, pointId, new("review", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/final-confirmation")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Confirm(Guid projectId, Guid pointId, FieldPointFinalInput input, CancellationToken token)
        => Execute(projectId, pointId, new("confirm", input.OriginId, input), token);

    [HttpPost("field-repair-points/{pointId:guid}/incidents")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Incident(Guid projectId, Guid pointId, FieldPointIncidentInput input, CancellationToken token)
        => Execute(projectId, pointId, new("incident", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/stop-orders")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> Stop(Guid projectId, Guid pointId, FieldPointStopInput input, CancellationToken token)
        => Execute(projectId, pointId, new("stop", input.OriginId, input), token);
    [HttpPost("field-repair-points/{pointId:guid}/dispositions")]
    [ProducesResponseType<FieldPointActionView>(201)]
    public Task<IActionResult> DisposeIncident(Guid projectId, Guid pointId, FieldPointDispositionInput input, CancellationToken token)
        => Execute(projectId, pointId, new("dispose", input.OriginId, input), token);

    private async Task<IActionResult> Execute(Guid project, Guid point, FieldPointCommand command, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(project, await service.ExecuteAsync(actor, role, project, point, command,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }
    [HttpPost("field-repair-points/{pointId:guid}/source-submissions")]
    [ProducesResponseType<FieldDiscoveryView>(201)]
    public async Task<IActionResult> SubmitSource(Guid projectId, Guid pointId, FieldDiscoverySubmitInput input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.SubmitSourceAsync(actor, role, projectId, pointId, input,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }
    [HttpPost("field-inspection-tasks/{taskId:guid}/repair-points")]
    [ProducesResponseType<FieldRepairPointViewDto>(201)]
    public async Task<IActionResult> Record(Guid projectId, Guid taskId, FieldRepairPointCreateDto input, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        return Map(projectId, await service.RecordAsync(actor, role, projectId, taskId, input,
            keys.Count == 1 ? keys[0] : null, versions.Count == 1 ? versions[0] : null, token));
    }

    [HttpGet("field-repair-points")]
    [ProducesResponseType<FieldRepairPointPageDto>(200)]
    public async Task<IActionResult> List(Guid projectId, CancellationToken token, [FromQuery] Guid? parentTaskId = null,
        [FromQuery] string? state = null, [FromQuery] int limit = 50, [FromQuery] string? cursor = null, [FromQuery] int? flowVersion = null)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        if (flowVersion is not null)
            return flowVersion == 3 ? Map(projectId, await service.ReadPolicyAsync(actor, role, projectId, parentTaskId, state, limit, cursor, token))
                : Error(400, "validation_error");
        return Map(projectId, await service.ReadAsync(actor, role, projectId, null, parentTaskId, state, limit, cursor, token));
    }

    [HttpGet("field-repair-points/{pointId:guid}")]
    [ProducesResponseType<FieldRepairPointViewDto>(200)]
    public async Task<IActionResult> Get(Guid projectId, Guid pointId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthorized");
        return Map(projectId, await service.ReadAsync(actor, role, projectId, pointId, null, null, 1, null, token));
    }

    private ObjectResult Map(Guid project, RepairWorkflowResult result)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (result.Status >= 400)
        {
            var error = Error(result.Status, result.Code ?? "validation_error");
            if (result.Value is string[] reasons && error.Value is ProblemDetails problem) problem.Extensions["reasonCodes"] = reasons;
            return error;
        }
        if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
        if (result.Replayed) Response.Headers["Idempotency-Replayed"] = "true";
        if (result.Status == 201 && result.Value is FieldRepairPointViewDto point)
            Response.Headers.Location = $"/api/v1/projects/{project:D}/field-repair-points/{point.Id:D}";
        if (result.Status == 201 && result.Value is FieldDiscoveryView source)
            Response.Headers.Location = $"/api/v1/projects/{project:D}/field-observations/{source.Id:D}";
        if (result.Status == 201 && result.Value is FieldPointActionView action)
            Response.Headers.Location = $"/api/v1/projects/{project:D}/field-repair-points/{action.Point.Id:D}";
        return StatusCode(result.Status, result.Value);
    }
    private bool Actor(out Guid actor, out UserRoleCode role)
    {
        role = UserRoleCode.Unknown;
        return Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out actor) &&
            ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out role);
    }
    private ObjectResult Error(int status, string code)
    {
        Response.Headers.CacheControl = "private, no-store";
        var problem = new ProblemDetails { Status = status, Title = code, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
