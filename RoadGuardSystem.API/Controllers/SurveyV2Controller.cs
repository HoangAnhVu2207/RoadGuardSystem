using System.IdentityModel.Tokens.Jwt;
using System.ComponentModel.DataAnnotations;
using System.Text.Json;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.DataProtection;
using System.Security.Cryptography;
using RoadGuardSystem.DTOs.Collections;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.API.Extensions;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.BusinessObjects.Surveys;
using RoadGuardSystem.DTOs.Surveys;
using RoadGuardSystem.Services.Surveys;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.API.Controllers;

[ApiController]
[ApiVersion("1.0")]
[Route("api/v{version:apiVersion}")]
public sealed class SurveyV2Controller : ControllerBase
{
    private readonly ISurveyV2Service _service;

    public SurveyV2Controller(ISurveyV2Service service) => _service = service;

    [Authorize]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [HttpPost("projects/{projectId:guid}/survey-plans")]
    [ProducesResponseType<SurveyPlanV2ResponseDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreatePlan(Guid projectId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CreateSurveyPlanV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Idempotency-Key is required");
        var result = await _service.CreatePlanAsync(actor, role, projectId, request, idempotencyKey, CorrelationId(), cancellationToken);
        if (result.ScopeProblem is { } scopeProblem) return ScopeProblemResponse(scopeProblem);
        if (result.ScheduleError is { } scheduleError) return ScheduleProblem(scheduleError);
        if (result.Plan is not null) Response.Headers.ETag = $"\"{result.Plan.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success or SurveyV2ServiceStatus.Replayed when result.Plan is not null => Created($"/api/v1/survey-plans/{result.Plan.Id}", result.Plan),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.ProjectNotFound, "Not found"),
            SurveyV2ServiceStatus.ActivePlanConflict => ActivePlanProblem(result),
            SurveyV2ServiceStatus.SourceScopeConflict => ProblemResponse(409, "survey_source_scope_invalid", "Source scope is invalid"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Idempotency key was reused with a different request"),
            SurveyV2ServiceStatus.Conflict => ProblemResponse(409, ApiErrorCodes.SurveyInvalidStateTransition, "Plan creation conflict"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Survey plan validation failed")
        };
    }

    [Authorize, RoadGuardSystem.API.Authentication.WebCookieEligible]
    [HttpPost("survey-plans/{planId:guid}/occurrences/{occurrenceId:guid}/postpone")]
    [ProducesResponseType<SurveyPlanOccurrenceDto>(200)]
    public async Task<IActionResult> PostponeOccurrence(Guid planId, Guid occurrenceId, PostponeSurveyOccurrenceRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] string? key, [FromHeader(Name = "If-Match")] string? version, CancellationToken token)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (Request.Headers["Idempotency-Key"].Count != 1 || Request.Headers.IfMatch.Count != 1 || string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(version))
            return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        var result = await _service.PostponeOccurrenceAsync(actor, role, planId, occurrenceId, request, key, version, CorrelationId(), token);
        if (result.ScheduleError is { } error) return ScheduleProblem(error);
        if (result.Code is not null) return ProblemResponse(result.Status, result.Code, "Occurrence postponement failed");
        if (result.Occurrence is { } occurrence) { Response.Headers.ETag = $"\"{occurrence.Version}\""; return Ok(occurrence); }
        return ProblemResponse(result.Status, "not_found", "Occurrence not found");
    }

    [Authorize]
    [HttpPost("survey-plans/{planId:guid}/postpone")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public async Task<IActionResult> Postpone(Guid planId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, PostponeSurveyPlanV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        var result = await _service.PostponePlanAsync(actor, role, planId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken);
        if (result.ScheduleError is { } scheduleError) return ScheduleProblem(scheduleError);
        if (result.Plan is not null) Response.Headers.ETag = $"\"{result.Plan.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success or SurveyV2ServiceStatus.Replayed when result.Plan is not null => Ok(result.Plan),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.SurveyPlanNotFound, "Not found"),
            SurveyV2ServiceStatus.ConcurrencyConflict => ProblemResponse(412, ApiErrorCodes.ConcurrencyConflict, "Precondition failed"),
            SurveyV2ServiceStatus.ScopeIncompatible => ProblemResponse(409, "survey_scope_incompatible", "Survey scope is incompatible"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Idempotency key was reused with a different request"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Survey plan validation failed")
        };
    }

    [Authorize]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [HttpPost("projects/{projectId:guid}/survey-tasks")]
    [ProducesResponseType<SurveyTaskV2ResponseDto>(StatusCodes.Status201Created)]
    public async Task<IActionResult> CreateTask(Guid projectId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, CreateSurveyTaskV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Idempotency-Key is required");
        var result = await _service.CreateTaskAsync(actor, role, projectId, request, idempotencyKey, CorrelationId(), cancellationToken);
        if (result.ScopeProblem is { } scopeProblem) return ScopeProblemResponse(scopeProblem);
        if (result.ScheduleError is { } scheduleError) return ScheduleProblem(scheduleError);
        if (result.Task is not null) Response.Headers.ETag = $"\"{result.Task.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success or SurveyV2ServiceStatus.Replayed when result.Task is not null => Created($"/api/v1/survey-tasks/{result.Task.Id}", result.Task),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.ProjectNotFound, "Not found"),
            SurveyV2ServiceStatus.OperatorNotFound => ProblemResponse(404, ApiErrorCodes.IdentityUserNotFound, "Operator not found"),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.TaskPlanMismatch => ProblemResponse(409, "survey_task_plan_mismatch", "Task scope or type does not match plan"),
            SurveyV2ServiceStatus.PlanStateConflict => ProblemResponse(409, "survey_plan_state_conflict", "Plan state does not allow task creation"),
            SurveyV2ServiceStatus.SourceScopeConflict => ProblemResponse(409, "survey_source_scope_invalid", "Source scope is invalid"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Idempotency key was reused with a different request"),
            SurveyV2ServiceStatus.Conflict => ProblemResponse(409, ApiErrorCodes.SurveyInvalidStateTransition, "Task creation conflict"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Survey task validation failed")
        };
    }

    [Authorize]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [HttpGet("survey-tasks/{taskId:guid}")]
    [ProducesResponseType<SurveyTaskV2ResponseDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> GetTask(Guid taskId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        var result = await _service.GetTaskAsync(actor, role, taskId, cancellationToken);
        if (result.Task is not null) Response.Headers.ETag = $"\"{result.Task.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success when result.Task is not null => Ok(result.Task),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            _ => ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found")
        };
    }

    [Authorize]
    [HttpGet("survey-tasks/{taskId:guid}/eligible-drones")]
    [ProducesResponseType<CollectionPage<EligibleDroneDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> EligibleDrones(Guid taskId, [FromServices] IDataProtectionProvider protection,
        CancellationToken cancellationToken, [FromQuery] int limit = 25, [FromQuery] string? cursor = null)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (role != UserRoleCode.DroneOperator) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        var access = await _service.GetTaskAsync(actor, role, taskId, cancellationToken);
        if (access.Status == SurveyV2ServiceStatus.Forbidden) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (access.Status != SurveyV2ServiceStatus.Success) return ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found");
        if (limit is < 1 or > 100 || Request.Query.Any(q => q.Key is not ("limit" or "cursor") || q.Value.Count != 1))
            return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid query");
        if (Request.Query.ContainsKey("cursor") && string.IsNullOrEmpty(cursor))
            return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");
        var protector = protection.CreateProtector("RoadGuard.SurveyEligibleDrones.v1", actor.ToString("D"), taskId.ToString("D"));
        Guid? afterId = null;
        if (cursor is not null)
        {
            if (cursor.Length is 0 or > 4096) return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");
            try
            {
                if (!Guid.TryParseExact(protector.Unprotect(cursor), "D", out var id) || id == Guid.Empty)
                    return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");
                afterId = id;
            }
            catch (CryptographicException) { return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor"); }
        }
        var result = await _service.ListEligibleDronesAsync(actor, role, taskId, afterId, limit + 1, cancellationToken);
        if (result.Status == SurveyV2ServiceStatus.Forbidden) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (result.Status != SurveyV2ServiceStatus.Success) return ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found");
        var items = result.Items.Take(limit).ToArray();
        var nextCursor = result.Items.Count > limit ? protector.Protect(items[^1].Id.ToString("D")) : null;
        return Ok(new CollectionPage<EligibleDroneDto>(items, nextCursor));
    }

    [Authorize, HttpGet("survey-plans/{id:guid}")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [ProducesResponseType<SurveyPlanV2ResponseDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> ReadPlan(Guid id, CancellationToken token) => ReadResource(id, "plan", token);
    [Authorize, HttpGet("datasets/{id:guid}")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [ProducesResponseType<DatasetDetailView>(StatusCodes.Status200OK)]
    public Task<IActionResult> ReadDataset(Guid id, CancellationToken token) => ReadResource(id, "dataset", token);
    [Authorize, HttpGet("survey-tasks/{id:guid}/work-package")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public Task<IActionResult> ReadWorkPackage(Guid id, CancellationToken token) => ReadResource(id, "work-package", token);
    private async Task<IActionResult> ReadResource(Guid id, string resource, CancellationToken token)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        var result = await _service.ReadResourceAsync(actor, role, id, resource, token);
        if (resource is "plan" or "dataset") Response.Headers.CacheControl = "no-store";
        if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
        return result.Status == SurveyV2ServiceStatus.Success ? Ok(result.Value) : result.Status == SurveyV2ServiceStatus.Forbidden ?
            ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden") : ProblemResponse(404, ApiErrorCodes.NotFound, "Not found");
    }

    [Authorize]
    [HttpGet("me/survey-tasks")]
    public async Task<IActionResult> ListMyTasks([FromQuery] string? cursor, [FromQuery] int? limit, [FromQuery] string? status = null, [FromQuery] string? statusGroup = null, [FromQuery] string? search = null, CancellationToken cancellationToken = default)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (role != UserRoleCode.DroneOperator) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (limit is < 1 or > 100) return ProblemResponse(400, ApiErrorCodes.ValidationError, "Limit must be between 1 and 100");
        var page = await _service.ListMyTasksAsync(actor, role, cursor, limit, new(status, statusGroup, Search: search), cancellationToken);
        return page is null ? ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid survey task list parameters") : Ok(page);
    }

    [Authorize]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [HttpGet("survey-tasks/{taskId:guid}/datasets")]
    [ProducesResponseType<CollectionPage<DatasetListItemDto>>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    public async Task<IActionResult> ListTaskDatasets(Guid taskId, [FromServices] IDataProtectionProvider protection,
        CancellationToken cancellationToken, [FromQuery, Range(1, 100)] int limit = 25,
        [FromQuery, StringLength(4096)] string? cursor = null)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (limit is < 1 or > 100 || Request.Query.Any(q => q.Key is not ("limit" or "cursor") || q.Value.Count != 1))
            return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid query");
        if (Request.Query.ContainsKey("cursor") && string.IsNullOrEmpty(cursor) || cursor is { Length: > 4096 })
            return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");

        if (role == UserRoleCode.DroneOperator &&
            User.Identity?.AuthenticationType == RoadGuardSystem.API.Authentication.WebCookieConfiguration.Scheme)
            return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");

        var protector = protection.CreateProtector("RoadGuard.SurveyTaskDatasets.v1", actor.ToString("D"), taskId.ToString("D"));
        DatasetListCursor? after = null;
        if (cursor is not null)
        {
            try
            {
                after = JsonSerializer.Deserialize<DatasetListCursor>(protector.Unprotect(cursor));
                if (after is null || after.Id == Guid.Empty)
                    return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");
            }
            catch (Exception exception) when (exception is CryptographicException or FormatException or JsonException)
            {
                return ProblemResponse(400, ApiErrorCodes.ValidationError, "Invalid cursor");
            }
        }

        var result = await _service.ListTaskDatasetsAsync(actor, role, taskId, after?.SubmittedAt, after?.Id, limit + 1, cancellationToken);
        if (result.Status == SurveyV2ServiceStatus.Forbidden) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (result.Status != SurveyV2ServiceStatus.Success) return ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found");
        var items = result.Items.Take(limit).ToArray();
        var nextCursor = result.Items.Count > limit
            ? protector.Protect(JsonSerializer.Serialize(new DatasetListCursor(items[^1].SubmittedAt, items[^1].Id)))
            : null;
        return Ok(new CollectionPage<DatasetListItemDto>(items, nextCursor));
    }

    private sealed record DatasetListCursor(DateTimeOffset? SubmittedAt, Guid Id);

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/datasets")]
    public async Task<IActionResult> SubmitDataset(
        Guid taskId,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey,
        [FromHeader(Name = "If-Match")] string? ifMatch,
        SubmitDatasetRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        var result = await _service.SubmitDatasetAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken);
        if (result.ScheduleError is { } scheduleError) return ScheduleProblem(scheduleError);
        if (result.Dataset is not null) Response.Headers.ETag = $"\"{result.Dataset.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success or SurveyV2ServiceStatus.Replayed when result.Dataset is not null => Created($"/api/v1/datasets/{result.Dataset.Id}", result.Dataset),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found"),
            SurveyV2ServiceStatus.ConcurrencyConflict => ProblemResponse(412, ApiErrorCodes.ConcurrencyConflict, "Precondition failed"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Idempotency key was reused with a different request"),
            SurveyV2ServiceStatus.Conflict => ProblemResponse(409, ApiErrorCodes.SurveyInvalidStateTransition, "Dataset submission is not allowed"),
            SurveyV2ServiceStatus.ScopeIncompatible => ProblemResponse(409, "survey_scope_incompatible", "Survey scope is incompatible"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Dataset validation failed")
        };
    }

    [Authorize]
    [HttpGet("datasets/{datasetId:guid}/coverage")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public async Task<IActionResult> GetDatasetCoverage(Guid datasetId, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        var result = await _service.GetDatasetCoverageAsync(actor, role, datasetId, cancellationToken);
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success when result.Coverage is not null => Ok(result.Coverage),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.NotFound, "Not found"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Coverage data is invalid")
        };
    }

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/accept")]
    public async Task<IActionResult> AcceptTask(Guid taskId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        return MapTaskMutation(await _service.AcceptTaskAsync(actor, role, taskId, idempotencyKey, ifMatch, CorrelationId(), cancellationToken));
    }

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/decline")]
    public async Task<IActionResult> DeclineTask(Guid taskId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, SurveyTaskReasonV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        return MapTaskMutation(await _service.DeclineTaskAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken));
    }

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/cancel")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public async Task<IActionResult> CancelTask(Guid taskId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, SurveyTaskReasonV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        return MapTaskMutation(await _service.CancelTaskAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken));
    }

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/reassign")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public async Task<IActionResult> ReassignTask(Guid taskId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, ReassignSurveyTaskV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        return MapTaskMutation(await _service.ReassignTaskAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken));
    }

    [Authorize]
    [HttpPost("survey-tasks/{taskId:guid}/supplements")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    public async Task<IActionResult> RequestSupplement(Guid taskId, [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, SupplementSurveyTaskV2RequestDto request, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        var result = await _service.RequestSupplementAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken);
        var response = MapTaskMutation(result);
        if (result.Task is not null && response is ObjectResult { StatusCode: 200 })
        {
            response = Created($"/api/v1/survey-tasks/{result.Task.SupplementTaskId ?? result.Task.Id}", result.Task);
        }
        return response;
    }

    [Authorize, HttpPost("survey-tasks/{taskId:guid}/complete")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [ProducesResponseType<SurveyTaskV2ResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status400BadRequest)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status401Unauthorized)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status403Forbidden)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status404NotFound)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status422UnprocessableEntity)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status428PreconditionRequired)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<IActionResult> CompleteTask(Guid taskId, CompleteSurveyTaskRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] string? idempotencyKey, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken cancellationToken)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(idempotencyKey) || string.IsNullOrWhiteSpace(ifMatch)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        return MapTaskMutation(await _service.CompleteTaskAsync(actor, role, taskId, request, idempotencyKey, ifMatch, CorrelationId(), cancellationToken));
    }

    [Authorize, HttpPost("survey-plans/{planId:guid}/complete")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [ProducesResponseType<SurveyPlanV2ResponseDto>(StatusCodes.Status200OK)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status409Conflict)]
    [ProducesResponseType<ProblemDetails>(StatusCodes.Status412PreconditionFailed)]
    public async Task<IActionResult> CompletePlan(Guid planId, CompleteSurveyPlanRequestDto request,
        [FromHeader(Name = "Idempotency-Key")] string? key, [FromHeader(Name = "If-Match")] string? expectedVersion, CancellationToken token)
    {
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(expectedVersion)) return ProblemResponse(428, ApiErrorCodes.ValidationError, "Required precondition headers are missing");
        var result = await _service.CompletePlanAsync(actor, role, planId, request, key, expectedVersion, token);
        if (result.Plan is not null) { Response.Headers.ETag = $"\"{result.Plan.Version}\""; return Ok(result.Plan); }
        if (result.Status == SurveyV2ServiceStatus.PlanCompletionBlocked)
        {
            var problem = ProblemResponse(409, "survey_plan_completion_blocked", "Plan completion is blocked");
            ((ProblemDetails)problem.Value!).Extensions["reasonCode"] = result.ReasonCode;
            return problem;
        }
        return result.Status switch
        {
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.SurveyPlanNotFound, "Not found"),
            SurveyV2ServiceStatus.ConcurrencyConflict => ProblemResponse(412, ApiErrorCodes.ConcurrencyConflict, "Plan version stale"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Key reused with different command"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Invalid completion command")
        };
    }
    private ObjectResult ActivePlanProblem(SurveyV2ServiceResult result)
    {
        var problem = ProblemResponse(409, "survey_active_plan_conflict", "An active plan already exists for this project, road and survey type");
        var details = (ProblemDetails)problem.Value!;
        details.Extensions["existingPlanId"] = result.ExistingPlanId;
        details.Extensions["existingPlanStatus"] = result.ExistingPlanStatus;
        return problem;
    }

    private ObjectResult MapTaskMutation(SurveyV2ServiceResult result)
    {
        if (result.ScopeProblem is { } scopeProblem) return ScopeProblemResponse(scopeProblem);
        if (result.ScheduleError is { } scheduleError) return ScheduleProblem(scheduleError);
        if (result.ReasonCode is { } reasonCode) return ProblemResponse(409, reasonCode, "Survey GPS validation blocks task completion");
        if (result.Task is not null) Response.Headers.ETag = $"\"{result.Task.Version}\"";
        return result.Status switch
        {
            SurveyV2ServiceStatus.Success or SurveyV2ServiceStatus.Replayed when result.Task is not null => Ok(result.Task),
            SurveyV2ServiceStatus.Forbidden => ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden"),
            SurveyV2ServiceStatus.NotFound => ProblemResponse(404, ApiErrorCodes.SurveyRequestNotFound, "Not found"),
            SurveyV2ServiceStatus.ConcurrencyConflict => ProblemResponse(412, ApiErrorCodes.ConcurrencyConflict, "Precondition failed"),
            SurveyV2ServiceStatus.IdempotentConflict => ProblemResponse(409, ApiErrorCodes.DuplicateRequest, "Idempotency key was reused with a different request"),
            SurveyV2ServiceStatus.OperatorNotFound => ProblemResponse(404, ApiErrorCodes.IdentityUserNotFound, "Operator not found"),
            SurveyV2ServiceStatus.Conflict => ProblemResponse(409, ApiErrorCodes.SurveyInvalidStateTransition, "Survey task transition is not allowed"),
            SurveyV2ServiceStatus.ScopeIncompatible => ProblemResponse(409, "survey_scope_incompatible", "Survey scope is incompatible"),
            _ => ProblemResponse(422, ApiErrorCodes.SurveyValidationFailed, "Survey task validation failed")
        };
    }

    private bool TryGetActor(out Guid id, out UserRoleCode role)
    {
        id = Guid.Empty; role = UserRoleCode.Unknown;
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out id)) return false;
        try { role = UserRoleCodeExtensions.FromDbCode(User.FindFirstValue("role") ?? string.Empty); return role != UserRoleCode.Unknown; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private Guid? CorrelationId() => Guid.TryParse(HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString(), out var value) ? value : null;
    private ObjectResult ScopeProblemResponse(SurveyScopeProblem problem)
    {
        var (status, title) = problem.ToHttpStatus();
        var result = ProblemResponse(status, problem.Code, title);
        ((ProblemDetails)result.Value!).AddSurveyScopeDetails(problem);
        return result;
    }

    private ObjectResult ScheduleProblem(SurveyScheduleError error)
    {
        var (status, title) = error.Code switch
        {
            "survey_schedule_conflict" => (409, "Survey schedule conflicts with an existing plan"),
            "survey_warranty_required" => (422, "An applicable warranty is required"),
            "survey_warranty_selection_required" => (422, "Select an applicable warranty"),
            "survey_outside_warranty" => (422, "Survey time falls outside the warranty"),
            "survey_time_range_invalid" => (422, "Survey time range is invalid"),
            "survey_supplement_due_at_required" => (422, "Set a future deadline for the supplement"),
            _ => (422, "Survey recurrence is invalid")
        };
        var result = ProblemResponse(status, error.Code, title);
        ((ProblemDetails)result.Value!).AddSurveyScheduleDetails(error);
        return result;
    }

    private ObjectResult ProblemResponse(int status, string code, string title)
    {
        var problem = new ProblemDetails { Status = status, Title = title, Detail = "The survey request could not be completed.", Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
