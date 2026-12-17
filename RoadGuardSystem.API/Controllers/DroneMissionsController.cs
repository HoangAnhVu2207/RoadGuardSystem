using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Surveys;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.Surveys;
using RoadGuardSystem.Services.Surveys;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, AuthenticationChallengeCode("unauthenticated")]
[Route("api/v{version:apiVersion}")]
public sealed class DroneMissionsController(RoadGuardDbContext db, TimeProvider clock) : ControllerBase
{
    private const string Collection = "projects/{projectId}/drone-missions";
    private const string Detail = Collection + "/{missionId}";
    private const UserRoleCode Pm = UserRoleCode.ProjectManager;
    private const UserRoleCode Operator = UserRoleCode.DroneOperator;
    private readonly DroneMissionService _service = new(new DroneMissionRepository(db, clock));

    [HttpPost(Collection, Name = "W32"), WebCookieEligible]
    public Task<IActionResult> Offer(string projectId, DroneMissionOffer input, CancellationToken ct)
        => Execute(Pm, (repo, actor) => repo.OfferAsync(actor, Id(projectId), input.ToCommand(), Command(false), ct));

    [HttpGet(Collection, Name = "W38"), WebCookieEligible]
    public Task<IActionResult> List(string projectId, string? cursor, string? limit, CancellationToken ct)
        => Execute(Pm, (repo, actor) => repo.ListAsync(actor, Id(projectId), After(cursor), Limit(limit), ct));

    [HttpGet("projects/{projectId}/operations/drone-missions", Name = "searchProjectDroneMissions"), WebCookieEligible]
    [ProducesResponseType<DroneMissionOperationsPage>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(403)]
    public Task<IActionResult> Search(string projectId, [FromServices] IRoutingCursorCodec codec,
        [FromQuery] string? search, [FromQuery] Guid? routeId, [FromQuery] Guid? operatorId,
        [FromQuery] string? state, [FromQuery] string? cursor, [FromQuery] string? limit,
        [FromQuery] string? sort, [FromQuery] bool? needsSupplement, [FromQuery] string? aiState, CancellationToken ct)
        => Execute(Pm, (repo, actor) => repo.SearchAsync(actor, Id(projectId),
            new(search, routeId, operatorId, state, Limit(limit), cursor, sort, needsSupplement, aiState), codec, ct));

    [HttpGet(Detail, Name = "W33"), WebCookieEligible]
    public Task<IActionResult> Read(string projectId, string missionId, CancellationToken ct)
        => Execute(null, (repo, actor) => repo.ReadAsync(actor, Id(projectId), Id(missionId), ct));

    [HttpPost(Detail + "/supplements", Name = "W34"), WebCookieEligible]
    public Task<IActionResult> Supplement(string projectId, string missionId, DroneSupplementInput input, CancellationToken ct)
        => Execute(Pm, (repo, actor) => repo.SupplementAsync(actor, Id(projectId), Id(missionId), input.ToCommand(), Command(true), ct));

    [HttpPost(Detail + "/strip-confirmations", Name = "confirmDroneStrips"), WebCookieEligible]
    public Task<IActionResult> ConfirmStrips(string projectId, string missionId, DroneStripConfirmationInput input, CancellationToken ct)
        => Execute(Pm, (repo, actor) => repo.ConfirmStripsAsync(actor, Id(projectId), Id(missionId), input.ToCommand(), Command(true), ct));

    [HttpGet("me/drone-missions", Name = "M15")]
    public Task<IActionResult> OwnMissions(string? cursor, string? limit, CancellationToken ct, [FromQuery] string? search = null)
        => Execute(Operator, (repo, actor) => repo.ListAsync(actor, null, After(cursor), Limit(limit), ct, search));

    [HttpPost(Detail + "/response", Name = "M17")]
    public Task<IActionResult> Respond(string projectId, string missionId, DroneMissionResponse input, CancellationToken ct)
        => Execute(Operator, (repo, actor) => repo.RespondAsync(actor, Id(projectId), Id(missionId), input.ToCommand(), Command(true), ct));

    [HttpPost(Detail + "/legs/{legId}/clips", Name = "M18")]
    public Task<IActionResult> Attach(string projectId, string missionId, string legId, DroneClipInput input, CancellationToken ct)
        => Execute(Operator, (repo, actor) => repo.AttachClipAsync(actor, Id(projectId), Id(missionId), Id(legId), input.ToCommand(), Command(true), ct));

    [HttpGet(Detail + "/coverage", Name = "M19")]
    public Task<IActionResult> Coverage(string projectId, string missionId, CancellationToken ct)
        => Execute(Operator, (repo, actor) => repo.CoverageAsync(actor, Id(projectId), Id(missionId), ct));

    [HttpGet(Detail + "/eligible-drones", Name = "M32")]
    public Task<IActionResult> Drones(string projectId, string missionId, string? cursor, string? limit, CancellationToken ct)
        => Execute(Operator, (repo, actor) => repo.DronesAsync(actor, Id(projectId), Id(missionId), After(cursor), Limit(limit), ct));

    private async Task<IActionResult> Execute(UserRoleCode? required,
        Func<IDroneMissionRepository, DroneMissionActor, Task<DroneMissionResult>> operation)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var id) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return ProblemResult(401, "unauthenticated");
        try
        {
            var result = await _service.ForAsync(new(id, role), required, repo => operation(repo, new(id, role)));
            if (result.Version is not null) Response.Headers.ETag = $"\"{result.Version}\"";
            return StatusCode(result.Status, result.Payload);
        }
        catch (DroneMissionException e)
        {
            return ProblemResult(e.Status, e.Code);
        }
    }

    private ObjectResult ProblemResult(int status, string code)
    {
        var details = new ProblemDetails { Status = status, Title = "Drone mission request failed", Instance = Request.Path };
        details.Extensions["code"] = code;
        details.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
            ?? HttpContext.TraceIdentifier;
        return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }

    private DroneMissionCommand Command(bool requireVersion)
    {
        var keys = Request.Headers["Idempotency-Key"];
        if (keys.Count == 0) throw new DroneMissionException(428, "idempotency_key_required");
        if (keys.Count != 1) throw new DroneMissionException(400, "bad_request");
        var key = Id(keys[0]);
        if (!requireVersion) return new(key, null);
        var matches = Request.Headers.IfMatch;
        if (matches.Count == 0) throw new DroneMissionException(428, "precondition_required");
        var etag = matches[0];
        if (matches.Count != 1 || etag is not { Length: 14 } || etag[0] != '"' || etag[^1] != '"')
            throw new DroneMissionException(400, "bad_request");
        Span<byte> bytes = stackalloc byte[8];
        if (!Convert.TryFromBase64Chars(etag.AsSpan(1, 12), bytes, out var length) || length != bytes.Length)
            throw new DroneMissionException(400, "bad_request");
        return new(key, etag[1..^1]);
    }

    private static Guid? After(string? text) => text is null ? null : Id(text);
    private static int Limit(string? value) => value is null ? 50
        : int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var limit) && limit is >= 1 and <= 100
            ? limit : throw new DroneMissionException(400, "bad_request");
    private static Guid Id(string? text) => Guid.TryParseExact(text, "D", out var id) && id != Guid.Empty
        ? id : throw new DroneMissionException(400, "bad_request");
}

public static class DroneMissionCommands
{
    public static OfferDroneMission ToCommand(this DroneMissionOffer input) =>
        new(input.RouteId, input.OperatorId, input.GeometryVersion,
            // Leave null arrays and entries for the existing project-scoped validation.
            input.Legs?.Select(leg => leg is null ? null! : new MissionLeg(leg.LegId, leg.FromM, leg.ToM, leg.StripId)).ToArray()!,
            input.VerificationTargets?.Select(target => target is null ? null! :
                new MissionVerificationTarget(target.CaseId, target.ReportId, target.PointId)).ToArray()!, input.DueAt, input.PlanMode);

    public static RespondToDroneMission ToCommand(this DroneMissionResponse input) =>
        new(input.Decision, input.DroneId, input.Reason);

    public static AttachDroneClip ToCommand(this DroneClipInput input) =>
        new(input.VideoFileId, input.GeometryVersion, input.TelemetryFileId, input.ReplacesClipId);

    public static RequestDroneSupplement ToCommand(this DroneSupplementInput input) =>
        new(input.LegIds, input.Reason);

    public static ConfirmDroneStrips ToCommand(this DroneStripConfirmationInput input) =>
        new(input.ReviewIds);
}
