using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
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
[Route("api/v{version:apiVersion}/projects/{projectId:guid}")]
public sealed class NormalDispatchController(INormalDispatchService service) : ControllerBase
{
    [HttpGet("normal-repair-options")]
    [ProducesResponseType<NormalLotOption[]>(200)]
    public Task<IActionResult> Options(Guid projectId, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "options", null,
            new LotRead(null, null, null, 1), key, version), token), false, false);

    [HttpPost("normal-repair-lots/preview")]
    [ProducesResponseType<LotPreview>(200)]
    public Task<IActionResult> PreviewLot(Guid projectId, LotProposal input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "preview", null,
            input, key, version), token), false, false);

    [HttpPost("normal-repair-lots")]
    [ProducesResponseType<LotDetail>(201)]
    public Task<IActionResult> SubmitLot(Guid projectId, LotProposal input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "submit", null,
            input, key, version), token), true, false);

    [HttpGet("normal-repair-lots")]
    [ProducesResponseType<LotPage>(200)]
    public Task<IActionResult> Lots(Guid projectId, CancellationToken token,
        [FromQuery] Guid? measurementBatchId = null, [FromQuery] string? state = null, [FromQuery] Guid? afterId = null, [FromQuery] int limit = 20)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "list", null,
            new LotRead(measurementBatchId, state, afterId, limit), key, version), token), false, false);

    [HttpGet("normal-repair-lots/{lotId:guid}")]
    [ProducesResponseType<LotDetail>(200)]
    public Task<IActionResult> Lot(Guid projectId, Guid lotId, CancellationToken token, [FromQuery] int? revision = null)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "detail", lotId,
            new LotRead(null, null, null, 1, revision), key, version), token), false, false);

    [HttpPost("normal-repair-lots/{lotId:guid}/revisions")]
    [ProducesResponseType<LotDetail>(201)]
    public Task<IActionResult> ReviseLot(Guid projectId, Guid lotId, LotProposal input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "revise", lotId,
            input, key, version), token), true, true);

    [HttpPost("normal-repair-lots/{lotId:guid}/approve")]
    [ProducesResponseType<LotDetail>(201)]
    public Task<IActionResult> ApproveLot(Guid projectId, Guid lotId, LotDecision input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "approve", lotId,
            input, key, version), token), true, true);

    [HttpPost("normal-repair-lots/{lotId:guid}/request-revision")]
    [ProducesResponseType<LotDetail>(201)]
    public Task<IActionResult> ReturnLot(Guid projectId, Guid lotId, LotDecision input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "return", lotId,
            input, key, version), token), true, true);

    [HttpPost("normal-repair-lots/{lotId:guid}/dispatches")]
    [ProducesResponseType<NormalGroupDispatchReceipt>(201)]
    public Task<IActionResult> DispatchLot(Guid projectId, Guid lotId, LotDispatch input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "dispatch", lotId,
            input, key, version), token), true, true);

    [HttpGet("measurement-batches/{batchId:guid}/normal-reconciliation")]
    [ProducesResponseType<LotPreview>(200)]
    public Task<IActionResult> ReconcileLot(Guid projectId, Guid batchId, CancellationToken token)
        => Invoke((actor, role, key, version) => service.LotAsync(new(actor, role, projectId, "reconcile", null,
            batchId, key, version), token), false, false);

    [HttpGet("normal-dispatch-groups")]
    [ProducesResponseType<NormalGroupPageFact>(200)]
    public Task<IActionResult> List(Guid projectId, CancellationToken token, [FromQuery] Guid? afterGroupId = null, [FromQuery] int limit = 20)
        => Invoke((actor, role, _, _) => service.ListAsync(actor, role, projectId, afterGroupId, limit, token));
    [HttpGet("normal-dispatch-candidates")]
    [ProducesResponseType<NormalGroupCandidatesFact>(200)]
    public Task<IActionResult> Candidates(Guid projectId, CancellationToken token)
        => Invoke((actor, role, _, _) => service.CandidatesAsync(actor, role, projectId, token));

    [HttpPost("repair-packages/{packageId:guid}/items/{itemId:guid}/grouping-contexts")]
    [ProducesResponseType<RoadGuardSystem.BusinessObjects.Repairs.NormalGroupingContext>(201)]
    public Task<IActionResult> Context(Guid projectId, Guid packageId, Guid itemId, NormalGroupingContextInput input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.ContextAsync(actor, role, projectId, packageId, itemId, input, key, version, token), true, true);

    [HttpPost("normal-dispatch-groups")]
    [ProducesResponseType<NormalGroupFact>(201)]
    public Task<IActionResult> Create(Guid projectId, NormalGroupCreateInput input, CancellationToken token)
        => Invoke((actor, role, key, _) => service.CreateAsync(actor, role, projectId, input, key, token), true);

    [HttpGet("normal-dispatch-groups/{groupId:guid}")]
    [ProducesResponseType<NormalGroupFact>(200)]
    public Task<IActionResult> Get(Guid projectId, Guid groupId, CancellationToken token)
        => Invoke((actor, role, _, _) => service.ReadAsync(actor, role, projectId, groupId, token));

    [HttpPost("normal-dispatch-groups/{groupId:guid}/closure")]
    [ProducesResponseType<NormalGroupFact>(200)]
    public Task<IActionResult> Close(Guid projectId, Guid groupId, NormalGroupCloseInput input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.CloseAsync(actor, role, projectId, groupId, input, key, version, token), true, true);

    [HttpPost("normal-dispatch-groups/{groupId:guid}/dispatches")]
    [ProducesResponseType<NormalGroupDispatchReceipt>(201)]
    public Task<IActionResult> Dispatch(Guid projectId, Guid groupId, NormalGroupDispatchInput input, CancellationToken token)
        => Invoke((actor, role, key, version) => service.DispatchAsync(actor, role, projectId, groupId, input, key, version, token), true, true);

    [HttpGet("normal-dispatch-groups/{groupId:guid}/dispatches/{intentId:guid}")]
    [ProducesResponseType<NormalGroupDispatchProgress>(200)]
    public Task<IActionResult> Progress(Guid projectId, Guid groupId, Guid intentId, CancellationToken token)
        => Invoke((actor, role, _, _) => service.DispatchProgressAsync(actor, role, projectId, groupId, intentId, token));

    private async Task<IActionResult> Invoke(Func<Guid, UserRoleCode, string, string, Task<RepairWorkflowResult>> apply,
        bool writes = false, bool precondition = false)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role)) return Error(401, "unauthorized");
        var keys = Request.Headers["Idempotency-Key"]; var versions = Request.Headers.IfMatch;
        if (keys.Count > 1 || versions.Count > 1) return Error(400, "validation_error");
        var key = keys.Count == 1 ? keys[0] : null;
        if (writes && string.IsNullOrWhiteSpace(key) || precondition && versions.Count == 0) return Error(428, "precondition_required");
        if (writes && (key!.Length > 150 || key.Any(c => c is < '!' or > '~' or ','))) return Error(400, "validation_error");
        var version = "";
        if (precondition)
        {
            var etag = versions[0]!;
            if (etag.Length is < 3 or > 130 || etag[0] != '"' || etag[^1] != '"' || etag[1..^1].Any(c => c is < '!' or > '~' or '"' or ','))
                return Error(400, "validation_error");
            version = etag[1..^1];
        }
        var result = await apply(actor, role, key ?? "", version);
        if (result.Status >= 400)
        {
            var response = Error(result.Status, result.Code ?? "validation_error");
            if (response.Value is ProblemDetails problem && result.Value is LotProblem[] reasons)
                problem.Extensions["blockingReasons"] = reasons;
            return response;
        }
        if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
        if (result.Replayed) Response.Headers["Idempotency-Replayed"] = "true";
        return StatusCode(result.Status, result.Value);
    }

    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = code, Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new(problem) { StatusCode = status };
    }
}
