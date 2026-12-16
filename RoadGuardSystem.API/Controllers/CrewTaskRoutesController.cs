using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Authorization;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Projects;
using RoadGuardSystem.Repositories;
using RoadGuardSystem.Repositories.Implementations.Inspections;
using RoadGuardSystem.Repositories.Implementations.Surveys;
using RoadGuardSystem.Repositories.Integration;
using RoadGuardSystem.Services.Authorization;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize, WebCookieEligible]
[AuthenticationChallengeCode("unauthenticated")]
[Route("api/v{version:apiVersion}/projects/{projectId}")]
public sealed class CrewTaskRoutesController(RoadGuardDbContext db, IProjectScopeGuard scope, TimeProvider clock) : ControllerBase
{
    [HttpGet("routes", Name = "ListProjectRoutes")]
    [ProducesResponseType<ProjectRouteListDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListProjectRoutes(string projectId, [FromQuery] string? cursor,
        [FromQuery] string? limit, CancellationToken token)
    {
        if (!TryUuid(projectId, out var project) || !TryPage(cursor, limit, out var after, out var pageSize))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: true, token);
        if (denied is not null)
            return denied;

        var routes = await CrewTaskRouteResolver.ListAsync(db, project, after, pageSize + 1, token);
        var items = routes.Take(pageSize).Select(row => new ProjectRouteItemDto(row.RouteId, row.GeometryVersion)).ToArray();
        return Ok(new ProjectRouteListDto(items, routes.Length > pageSize ? items[^1].RouteId.ToString("D") : null));
    }

    [HttpGet("routes/{routeId}", Name = "W39")]
    [ProducesResponseType<CrewTaskRouteResponseDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ReadRoute(string projectId, string routeId, CancellationToken token)
    {
        if (!TryUuid(projectId, out var project) || !TryUuid(routeId, out var route))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: true, token);
        if (denied is not null)
            return denied;

        var snapshot = await CrewTaskRouteResolver.ReadAsync(db, project, route, token);
        if (snapshot is null)
            return Error(StatusCodes.Status404NotFound, "not_found");

        var sections = snapshot.Sections.Select(section => new CrewTaskRouteSectionDto(section.SectionId,
            section.FromM, section.ToM, section.WidthM, section.WarrantyEndsAt, section.RoadSectionVersionId)).ToArray();
        var strips = await DroneMissionRepository.ReadStripsAsync(db, project, route, snapshot.GeometryVersion, token);
        return Ok(new CrewTaskRouteResponseDto(snapshot.RouteId, snapshot.GeometryVersion, snapshot.Centerline, sections,
            snapshot.WarrantyEndsAt, strips.Length == 0 ? null : strips.Select(strip =>
                new CrewTaskRouteStripDto(strip.SectionId, strip.StripId, strip.FromM, strip.ToM)).ToArray()));
    }

    [HttpGet("assignees", Name = "W40")]
    [ProducesResponseType<ProjectEligibleAssigneesResponseDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAssignees(string projectId, [FromQuery] string? routeId, [FromQuery] string? role,
        [FromQuery] string? cursor, [FromQuery] string? limit, CancellationToken token)
    {
        var assigneeRole = role switch
        {
            "CREW" => UserRoleCode.RepairCrew,
            "OPERATOR" => UserRoleCode.DroneOperator,
            _ => UserRoleCode.Unknown
        };
        if (!TryUuid(projectId, out var project) || !TryUuid(routeId, out var route) ||
            assigneeRole == UserRoleCode.Unknown || !TryPage(cursor, limit, out var after, out var pageSize))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: false, token);
        if (denied is not null)
            return denied;

        if (await CrewTaskRouteResolver.ReadAsync(db, project, route, token) is null)
            return Error(StatusCodes.Status404NotFound, "not_found");

        var eligible = CrewTaskRouteResolver.EligibleAssignees(db, project, assigneeRole, clock.GetUtcNow());
        if (after != Guid.Empty)
            eligible = eligible.Where(user => user.Id.CompareTo(after) > 0);

        var items = await eligible.OrderBy(user => user.Id)
            .Select(user => new ProjectEligibleAssigneeDto(user.Id, user.DisplayName))
            .Take(pageSize + 1).ToArrayAsync(token);
        return Ok(items.Length <= pageSize
            ? new ProjectEligibleAssigneesResponseDto(items, null)
            : new ProjectEligibleAssigneesResponseDto(items[..pageSize], items[pageSize - 1].UserId.ToString("D")));
    }

    private async Task<ObjectResult?> AuthorizeProject(Guid projectId, bool allowSupervisor, CancellationToken token)
    {
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor) ||
            !ProjectRoleClaimParser.TryParse(User.FindFirstValue("role"), out var role))
            return Error(StatusCodes.Status401Unauthorized, "unauthenticated");

        if ((role != UserRoleCode.ProjectManager && (!allowSupervisor || role != UserRoleCode.Supervisor)) ||
            !await new AnhHuyFactsRepository(db).IsCurrentActorAsync(actor, role, token) ||
            await scope.AuthorizeAsync(actor, role, projectId, token) is null)
            return Error(StatusCodes.Status403Forbidden, "access_forbidden");

        return null;
    }

    private static bool TryUuid(string? input, out Guid value) =>
        Guid.TryParseExact(input, "D", out value) && value != Guid.Empty;

    private static bool TryPage(string? cursor, string? limit, out Guid after, out int pageSize)
    {
        after = Guid.Empty;
        pageSize = 50;
        return (cursor is null || TryUuid(cursor, out after)) &&
               (limit is null || int.TryParse(limit, NumberStyles.None, CultureInfo.InvariantCulture, out pageSize) &&
                   pageSize is >= 1 and <= 100);
    }

    private ObjectResult Error(int status, string code)
    {
        var details = new ProblemDetails { Status = status, Title = "Project route request failed", Instance = Request.Path };
        details.Extensions["code"] = code;
        details.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
            ?? Guid.NewGuid().ToString();
        return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
