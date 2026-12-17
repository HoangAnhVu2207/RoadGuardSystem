using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Text.Json.Serialization;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Routing;
using RoadGuardSystem.Services.Cases;

namespace RoadGuardSystem.API.Controllers;

[JsonUnmappedMemberHandling(JsonUnmappedMemberHandling.Disallow)]
public sealed record CaseRoutingDecisionDto(string Outcome, string Reason, Guid ReportId, Guid? EvidenceId = null,
    string? RoutingEvaluationVersion = null, RoutingWholeCaseAttestation? Attestation = null);

[ApiController, ApiVersion("1.0"), Authorize]
[Route("api/v{version:apiVersion}")]
public sealed class CaseRoutingController(IRoutingMapService service) : ControllerBase
{
    [HttpGet("company/road-map"), WebCookieEligible]
    [ProducesResponseType<RoutingMapView>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(401)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> Map([FromQuery] string? bbox = null, [FromQuery] int limit = 20,
        [FromQuery] string? cursor = null, [FromQuery] bool includeHistorical = false, CancellationToken cancellationToken = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        var result = await service.MapAsync(actor, role, bbox, limit, cursor, includeHistorical, cancellationToken);
        if (result.Value is RoutingMapView map)
        {
            var etag = $"\"{map.SnapshotVersion}\"";
            Response.Headers.ETag = etag;
            Response.Headers.CacheControl = "private, no-cache";
            if (Request.Headers.IfNoneMatch.Any(x => x == etag)) return StatusCode(304);
        }
        return Result(result);
    }

    [HttpGet("cases/{caseId:guid}/routing-candidates"), WebCookieEligible]
    [ProducesResponseType<RoutingCandidatesView>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    [ProducesResponseType<ProblemDetails>(412)]
    public async Task<IActionResult> Candidates(Guid caseId, [FromQuery] Guid reportId, [FromQuery] Guid? evidenceId = null,
        [FromQuery] int limit = 20, [FromQuery] string? cursor = null, CancellationToken cancellationToken = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        return Result(await service.CandidatesAsync(actor, role, caseId, reportId, evidenceId, limit, cursor, cancellationToken));
    }

    [HttpGet("projects/{projectId:guid}/verification-inbox"), WebCookieEligible]
    [ProducesResponseType<ReporterVerificationInboxPage>(200)]
    public async Task<IActionResult> VerificationInbox(Guid projectId, [FromQuery] int limit = 50,
        [FromQuery] string? cursor = null, CancellationToken token = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        return Result(await service.VerificationInboxAsync(actor, role, projectId, limit, cursor, token));
    }

    [HttpGet("projects/{projectId:guid}/operations/verification-inbox", Name = "searchProjectVerificationInbox"), WebCookieEligible]
    [ProducesResponseType<VerificationOperationsPage>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    public async Task<IActionResult> SearchVerification(Guid projectId, [FromQuery] string? search = null,
        [FromQuery] Guid? routeId = null, [FromQuery] DateTimeOffset? from = null, [FromQuery] DateTimeOffset? to = null,
        [FromQuery] string? status = null, [FromQuery] string? history = null, [FromQuery] int limit = 50,
        [FromQuery] string? cursor = null, [FromQuery] bool? ready = null, [FromQuery] string? sort = null, CancellationToken ct = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        return Result(await service.SearchVerificationAsync(actor, role, projectId,
            new(search, routeId, from, to, status, history, limit, cursor, ready, sort), ct));
    }

    [HttpGet("operations/routing-inbox", Name = "searchRoutingInbox"), WebCookieEligible]
    [ProducesResponseType<RoutingOperationsPage>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    public async Task<IActionResult> SearchRouting([FromQuery] string? search = null, [FromQuery] int limit = 50,
        [FromQuery] string? cursor = null, [FromQuery] string? sort = null, CancellationToken ct = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        return Result(await service.SearchReporterAsync(actor, role, search, limit, cursor, ct, sort));
    }

    [HttpGet("cases/{caseId:guid}/verification"), WebCookieEligible]
    [ProducesResponseType<ReporterVerificationView>(200)]
    public async Task<IActionResult> Verification(Guid caseId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        var result = await service.VerificationAsync(actor, role, caseId, token);
        if (result.Value is ReporterVerificationView view) Response.Headers.ETag = $"\"{view.Version}\"";
        return Result(result);
    }

    [HttpGet("routing-inbox"), WebCookieEligible]
    [ProducesResponseType<ReporterRoutingInboxPage>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    public async Task<IActionResult> ReporterInbox([FromQuery] int limit = 50, [FromQuery] string? cursor = null,
        CancellationToken token = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        return Result(await service.ReporterInboxAsync(actor, role, limit, cursor, token));
    }

    [HttpGet("cases/{caseId:guid}/routing"), WebCookieEligible]
    [ProducesResponseType<ReporterRoutingAssessment>(200)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    public async Task<IActionResult> AssessReporter(Guid caseId, [FromQuery] Guid reportId, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        Response.Headers.CacheControl = "private, no-store";
        var result = await service.AssessReporterAsync(actor, role, caseId, reportId, token);
        if (result.Value is ReporterRoutingAssessment assessment) Response.Headers.ETag = $"\"{assessment.Version}\"";
        return Result(result);
    }

    [HttpPost("cases/{caseId:guid}/route"), WebCookieEligible]
    [ProducesResponseType<ReporterRoutingAssigned>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    [ProducesResponseType<ProblemDetails>(412)]
    [ProducesResponseType<ProblemDetails>(422)]
    [ProducesResponseType<ProblemDetails>(428)]
    public async Task<IActionResult> AssignReporter(Guid caseId, ReporterRoutingAssignment request, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        if (ReadWriteHeaders(out var expected, out var key) is { } error) return error;
        var result = await service.AssignReporterAsync(actor, role, caseId, expected, request, key, Correlation(), token);
        if (result.Value is ReporterRoutingAssigned assigned) Response.Headers.ETag = $"\"{assigned.Version}\"";
        return Result(result);
    }

    [HttpGet("cases/{caseId:guid}/routing-decisions"), WebCookieEligible]
    [ProducesResponseType<RoutingDecisionPage>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    public async Task<IActionResult> History(Guid caseId, [FromQuery] int limit = 20, [FromQuery] string? cursor = null,
        CancellationToken cancellationToken = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        return Result(await service.HistoryAsync(actor, role, caseId, limit, cursor, cancellationToken));
    }

    [HttpPost("cases/{caseId:guid}/routing-decisions"), WebCookieEligible]
    [ProducesResponseType<RoutingWriteView>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(409)]
    [ProducesResponseType<ProblemDetails>(412)]
    [ProducesResponseType<ProblemDetails>(428)]
    public async Task<IActionResult> Decide(Guid caseId, CaseRoutingDecisionDto request, CancellationToken cancellationToken)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        if (ReadWriteHeaders(out var expected, out var key) is { } error) return error;
        var result = await service.DecideAsync(actor, role, caseId, expected, key,
            new(request.Outcome, request.Reason, request.ReportId, request.EvidenceId, request.RoutingEvaluationVersion, request.Attestation), Correlation(), cancellationToken);
        if (result.Value is RoutingWriteView write) Response.Headers.ETag = $"\"{write.CaseVersion}\"";
        return Result(result);
    }

    private ObjectResult? ReadWriteHeaders(out string expected, out string key)
    {
        expected = "";
        key = Request.Headers["Idempotency-Key"].ToString();
        var match = Request.Headers.IfMatch.ToString();
        if (Request.Headers.IfMatch.Count > 1 || Request.Headers["Idempotency-Key"].Count > 1) return Error(400, "validation_error");
        if (match.Length == 0 || key.Length == 0) return Error(428, "precondition_required");
        if (match.Length < 3 || match[0] != '"' || match[^1] != '"') return Error(400, "validation_error");
        expected = match[1..^1];
        try { if (Convert.FromBase64String(expected).Length != 8) return Error(400, "validation_error"); }
        catch (FormatException) { return Error(400, "validation_error"); }
        return null;
    }

    private Guid? Correlation() => Guid.TryParse(
        HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString(), out var value) ? value : null;

    private IActionResult Result(RoutingResult result) => result.Status == 200 ? Ok(result.Value) : Error(result.Status, result.Code!);
    private bool Actor(out Guid actor, out UserRoleCode role)
    {
        role = UserRoleCode.Unknown;
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out actor)) return false;
        try { role = UserRoleCodeExtensions.FromDbCode(User.FindFirstValue("role") ?? ""); return role != UserRoleCode.Unknown; }
        catch (ArgumentOutOfRangeException) { return false; }
    }
    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = "Routing request failed", Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString();
        return StatusCode(status, problem);
    }
}
