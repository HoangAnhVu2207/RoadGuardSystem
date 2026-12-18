using System.Globalization;
using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.BusinessObjects.Projects;
using RoadGuardSystem.Repositories.Projects;
using RoadGuardSystem.Repositories.Cases;
using RoadGuardSystem.Repositories.DirectoryQueries;
using RoadGuardSystem.Services.Staff;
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
public sealed class CrewTaskRoutesController(
    RoadGuardDbContext db, IProjectScopeGuard scope, TimeProvider clock, IProjectRouteSetupRepository setup) : ControllerBase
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
        var codes = await DisplayCodes.MapAsync(db, "ROUTE",
            routes.Select(row => DisplayCodes.ChildKey(project, row.RouteId)), token);
        var items = routes.Take(pageSize).Select(row => new ProjectRouteItemDto(row.RouteId, row.GeometryVersion,
            codes.GetValueOrDefault(DisplayCodes.ChildKey(project, row.RouteId)))).ToArray();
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

        Response.Headers.ETag = ProjectRouteSetupRepository.EntityTag(snapshot.GeometryVersion);
        var sections = snapshot.DisplaySections().Select(section => new CrewTaskRouteSectionDto(section.SectionId,
            section.FromM, section.ToM, section.WidthM, section.WarrantyEndsAt, section.RoadSectionVersionId)).ToArray();
        var strips = await DroneMissionRepository.ReadStripsAsync(db, project, route, snapshot.GeometryVersion, token);
        return Ok(new CrewTaskRouteResponseDto(snapshot.RouteId, snapshot.GeometryVersion, snapshot.Centerline, sections,
            snapshot.WarrantyEndsAt, strips.Length == 0 ? null : strips.Select(strip =>
                new CrewTaskRouteStripDto(strip.SectionId, strip.StripId, strip.FromM, strip.ToM)).ToArray(),
            snapshot.MeasuredVertices is null ? null : snapshot.SourceCurrent,
            await DisplayCodes.GetAsync(db, "ROUTE", DisplayCodes.ChildKey(project, route), token)));
    }

    [HttpGet("route-candidates", Name = "ListRouteCandidates")]
    [ProducesResponseType<ProjectRouteCandidatePageDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListRouteCandidates(string projectId, [FromQuery] string? cursor,
        [FromQuery] string? limit, CancellationToken token)
    {
        if (!TryUuid(projectId, out var project) || !TryPage(cursor, limit, out var after, out var pageSize))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: false, token);
        if (denied is not null) return denied;

        try
        {
            var candidates = await setup.CandidatesAsync(project, after, pageSize, token);
            return Ok(new ProjectRouteCandidatePageDto(candidates.Items.Select(item => new ProjectRouteCandidateDto(
                item.RoadSectionId, item.RoadSectionVersionId, item.SegmentSetId, item.Start, item.End, item.LengthM,
                item.WidthProfile.Select(width => new ProjectRouteWidthDto(width.FromM, width.ToM, width.WidthM)).ToArray(),
                item.WarrantyEndsAt, item.Warnings, item.RouteIds)).ToArray(), candidates.NextCursor));
        }
        catch (ProjectRouteSetupException e) { return Error(e.Status, e.Code, e.Ordinal); }
    }

    [HttpPost("routes", Name = "CreateProjectRoute")]
    [ProducesResponseType<ProjectRouteItemDto>(StatusCodes.Status201Created)]
    public Task<IActionResult> CreateProjectRoute(string projectId, ProjectRouteSetupRequestDto body,
        [FromHeader(Name = "Idempotency-Key")] string? key, CancellationToken token) =>
        WriteRouteAsync(projectId, null, body, key, null, token);

    [HttpPut("routes/{routeId}", Name = "ReplaceProjectRoute")]
    [ProducesResponseType<ProjectRouteItemDto>(StatusCodes.Status200OK)]
    public Task<IActionResult> ReplaceProjectRoute(string projectId, string routeId, ProjectRouteSetupRequestDto body,
        [FromHeader(Name = "Idempotency-Key")] string? key, [FromHeader(Name = "If-Match")] string? ifMatch, CancellationToken token) =>
        WriteRouteAsync(projectId, routeId, body, key, ifMatch, token);

    private async Task<IActionResult> WriteRouteAsync(string projectId, string? routeId, ProjectRouteSetupRequestDto body,
        string? key, string? ifMatch, CancellationToken token)
    {
        var parsedRoute = Guid.Empty;
        if (!TryUuid(projectId, out var project) || routeId is not null && !TryUuid(routeId, out parsedRoute))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: false, token);
        if (denied is not null) return denied;
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out var actor))
            return Error(StatusCodes.Status401Unauthorized, "unauthenticated");

        if (string.IsNullOrWhiteSpace(key)) return Error(428, "idempotency_key_required");
        key = key.Trim();
        if (key.Length > 200 || Request.Headers["Idempotency-Key"].Count != 1)
            return Error(400, "bad_request");
        if (routeId is not null && string.IsNullOrWhiteSpace(ifMatch))
            return Error(428, "if_match_required");
        if (body.Sections is not { Length: > 0 and <= 1000 })
            return Error(422, "route_sections_required");

        var sections = new ProjectRouteSelection[body.Sections.Length];
        for (var i = 0; i < sections.Length; i++)
        {
            var row = body.Sections[i];
            if (row is null || row.RoadSectionId == Guid.Empty || row.RoadSectionVersionId == Guid.Empty ||
                row.SegmentSetId == Guid.Empty || row.ReverseSection is not bool reverse)
                return Error(422, "route_section_invalid", i);
            sections[i] = new(row.RoadSectionId, row.RoadSectionVersionId, row.SegmentSetId, reverse);
        }

        try
        {
            var result = await setup.WriteAsync(project, actor, routeId is null ? null : parsedRoute, sections, key, ifMatch,
                async ct => await AuthorizeProject(project, allowSupervisor: false, ct) is null, token);
            Response.Headers.ETag = ProjectRouteSetupRepository.EntityTag(result.GeometryVersion);
            var payload = new ProjectRouteItemDto(result.RouteId, result.GeometryVersion);
            return routeId is null
                ? Created($"/api/v1/projects/{project}/routes/{result.RouteId}", payload)
                : Ok(payload);
        }
        catch (ProjectRouteSetupException e) { return Error(e.Status, e.Code, e.Ordinal); }
    }

    [HttpGet("assignees", Name = "W40")]
    [ProducesResponseType<ProjectEligibleAssigneesResponseDto>(StatusCodes.Status200OK)]
    public async Task<IActionResult> ListAssignees(string projectId, [FromQuery] string? routeId, [FromQuery] string? role,
        [FromQuery] string? cursor, [FromQuery] string? limit, [FromQuery] string? search, [FromQuery] string? sort,
        [FromServices] IRoutingCursorCodec cursors, CancellationToken token)
    {
        var assigneeRole = role switch
        {
            "CREW" => UserRoleCode.RepairCrew,
            "OPERATOR" => UserRoleCode.DroneOperator,
            _ => UserRoleCode.Unknown
        };
        search = DirectorySearch.Normalize(search);
        var byName = sort == "name" || search is not null;
        if (!TryUuid(projectId, out var project) || !TryUuid(routeId, out var route) ||
            assigneeRole == UserRoleCode.Unknown || sort is not null and not "name" || search?.Length > 255 ||
            !TryPage(byName ? null : cursor, limit, out var after, out var pageSize))
            return Error(StatusCodes.Status400BadRequest, "bad_request");

        var denied = await AuthorizeProject(project, allowSupervisor: false, token);
        if (denied is not null)
            return denied;

        if (await CrewTaskRouteResolver.ReadAsync(db, project, route, token) is null)
            return Error(StatusCodes.Status404NotFound, "not_found");

        var eligible = CrewTaskRouteResolver.EligibleAssignees(db, project, assigneeRole, clock.GetUtcNow());
        if (byName)
        {
            var actor = Guid.Parse(User.FindFirstValue(JwtRegisteredClaimNames.Sub)!);
            var binding = new { Operation = "w40-name-v1", actor, project, route, assigneeRole, search };
            if (!DirectoryCursor.TryDecode<DirectoryNamePosition>(cursors, cursor, binding, out var position))
                return Error(StatusCodes.Status400BadRequest, "bad_request");

            var users = await CrewTaskRouteResolver.AssigneesByName(eligible, search, position).Take(pageSize + 1)
                .Select(user => new ProjectEligibleAssigneeDto(user.Id, user.DisplayName)).ToArrayAsync(token);
            var next = users.Length > pageSize
                ? DirectoryCursor.Encode(cursors, new DirectoryNamePosition(users[pageSize - 1].DisplayName,
                    users[pageSize - 1].UserId), binding)
                : null;
            return Ok(new ProjectEligibleAssigneesResponseDto(users.Take(pageSize).ToArray(), next));
        }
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

    private ObjectResult Error(int status, string code, int? ordinal = null)
    {
        var details = new ProblemDetails { Status = status, Title = "Project route request failed", Instance = Request.Path };
        details.Extensions["code"] = code;
        if (ordinal.HasValue) details.Extensions["ordinal"] = ordinal.Value;
        details.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString()
            ?? Guid.NewGuid().ToString();
        return new(details) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
