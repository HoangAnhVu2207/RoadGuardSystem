using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.BusinessObjects.PersistenceFacts.Web;
using RoadGuardSystem.Repositories.Web;
using RoadGuardSystem.Services.Web;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
[Route("api/v{version:apiVersion}/projects/{projectId:guid}/operations")]
public sealed partial class OperationsController(OperationsService operations, IDataProtectionProvider protection) : ControllerBase
{
    [HttpGet("tasks", Name = "SearchOperationsTasks")]
    [ProducesResponseType<OperationsPage<OperationsTask>>(200)]
    public Task<IActionResult> Tasks(Guid projectId, [FromQuery] OperationsTasksQuery query, CancellationToken token) =>
        Run((actor, role) => operations.TasksAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("defects", Name = "SearchOperationsDefects")]
    [ProducesResponseType<OperationsPage<OperationsDefect>>(200)]
    public Task<IActionResult> Defects(Guid projectId, [FromQuery] OperationsDefectsQuery query, CancellationToken token) =>
        Run((actor, role) => operations.DefectsAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("routes", Name = "SearchOperationsRoutes")]
    [ProducesResponseType<OperationsPage<OperationsRoute>>(200)]
    public Task<IActionResult> Routes(Guid projectId, [FromQuery] OperationsRoutesQuery query, CancellationToken token) =>
        Run((actor, role) => operations.RoutesAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("packages", Name = "SearchOperationsPackages")]
    [ProducesResponseType<OperationsPage<OperationsPackage>>(200)]
    public Task<IActionResult> Packages(Guid projectId, [FromQuery] OperationsPackagesQuery query, CancellationToken token) =>
        Run((actor, role) => operations.PackagesAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("results", Name = "SearchOperationsResults")]
    [ProducesResponseType<OperationsPage<OperationsResult>>(200)]
    public Task<IActionResult> Results(Guid projectId, [FromQuery] OperationsResultsQuery query, CancellationToken token) =>
        Run((actor, role) => operations.ResultsAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("schedule", Name = "ListProjectOperationsSchedule")]
    [ProducesResponseType<OperationsPage<OperationsScheduleItem>>(200)]
    public Task<IActionResult> ProjectSchedule(Guid projectId, [FromQuery] OperationsScheduleQuery query, CancellationToken token) =>
        Run((actor, role) => operations.ScheduleAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("priorities", Name = "ListProjectOperationsPriorities")]
    [ProducesResponseType<OperationsPage<OperationsPriorityItem>>(200)]
    public Task<IActionResult> ProjectPriorities(Guid projectId, [FromQuery] OperationsPrioritiesQuery query, CancellationToken token) =>
        Run((actor, role) => operations.PrioritiesAsync(actor, role, projectId, query, Codec(), token));

    [HttpGet("~/api/v{version:apiVersion}/projects/operations/schedule", Name = "ListPortfolioOperationsSchedule")]
    [ProducesResponseType<OperationsPage<OperationsScheduleItem>>(200)]
    public Task<IActionResult> Schedule([FromQuery] OperationsScheduleQuery query, CancellationToken token) =>
        Run((actor, role) => operations.ScheduleAsync(actor, role, null, query, Codec(), token));

    [HttpGet("~/api/v{version:apiVersion}/projects/operations/priorities", Name = "ListPortfolioOperationsPriorities")]
    [ProducesResponseType<OperationsPage<OperationsPriorityItem>>(200)]
    public Task<IActionResult> Priorities([FromQuery] OperationsPrioritiesQuery query, CancellationToken token) =>
        Run((actor, role) => operations.PrioritiesAsync(actor, role, null, query, Codec(), token));

    [HttpGet("~/api/v{version:apiVersion}/projects/operations/summary", Name = "GetPortfolioOperationsSummary")]
    [ProducesResponseType<OperationsSummary>(200)]
    public Task<IActionResult> Summary([FromQuery] Guid[] projectIds,
        [FromQuery] DateTimeOffset? from, [FromQuery] DateTimeOffset? to, CancellationToken token) =>
        Run((actor, role) => operations.SummaryAsync(actor, role, projectIds, from, to, token));

    private async Task<IActionResult> Run<T>(Func<Guid, UserRoleCode, Task<T>> execute)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return Error(401, "unauthenticated");
        try
        {
            return Ok(await execute(actor, role));
        }
        catch (OperationsReadException error)
        {
            return Error(error.Status, error.Code);
        }
    }

    private OperationsCursorCodec Codec() =>
        new((binding, value) => ReadCursor(Protector(binding), value),
            (binding, position) => Protector(binding).Protect(JsonSerializer.Serialize(position)));

    private IDataProtector Protector(string binding) => protection.CreateProtector("RoadGuard.Operations.v1",
        ControllerContext.ActionDescriptor.ActionName, Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(binding))));

    private static OperationsCursor ReadCursor(IDataProtector protector, string value)
    {
        try
        {
            return JsonSerializer.Deserialize<OperationsCursor>(protector.Unprotect(value))
                ?? throw new OperationsReadException(400, "invalid_cursor");
        }
        catch (Exception error) when (error is CryptographicException or JsonException or FormatException)
        {
            throw new OperationsReadException(400, "invalid_cursor");
        }
    }

    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = "Operations request failed", Instance = Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.TraceIdentifier;
        return new(problem) { StatusCode = status };
    }
}
