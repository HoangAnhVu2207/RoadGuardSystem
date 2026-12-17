using System.IdentityModel.Tokens.Jwt;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Asp.Versioning;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.aBusinessObjects.Commons;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Middlewares;
using RoadGuardSystem.DTOs.Cases;
using RoadGuardSystem.Services.Cases;

namespace RoadGuardSystem.API.Controllers;

[ApiController, ApiVersion("1.0"), Authorize]
[Route("api/v{version:apiVersion}/cases/{caseId:guid}/reports")]
public sealed class CaseReportDetailsController(ICaseReportDetailsService service) : ControllerBase
{
    [HttpGet]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [ProducesResponseType<CaseReportDetailPageDto>(StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status400BadRequest, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    public async Task<IActionResult> List(Guid caseId, [FromQuery] int limit = 20, [FromQuery] string? cursor = null,
        [FromQuery] string? search = null, [FromQuery] string? sort = null, CancellationToken cancellationToken = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        var result = await service.ReadAsync(actor, role, caseId, limit, cursor, cancellationToken, search, sort);
        if (result.Status != 200) return Error(result.Status, result.Code!);
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Page);
    }

    [HttpGet("{reportId:guid}/files/{fileId:guid}"), WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType<CaseReportPreviewDto>(200)]
    [ProducesResponseType<ProblemDetails>(400)]
    [ProducesResponseType<ProblemDetails>(401)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    public async Task<IActionResult> Preview(Guid caseId, Guid reportId, Guid fileId,
        [FromServices] IDataProtectionProvider protection, [FromServices] TimeProvider clock, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        var result = await service.PreviewAsync(actor, role, caseId, reportId, fileId, null, token);
        if (result.Version is null) return Error(result.Status, result.Code!);
        var expires = clock.GetUtcNow().AddMinutes(10);
        var proof = PreviewProtector(protection, actor, caseId, reportId, fileId)
            .Protect(JsonSerializer.Serialize(new CasePreviewGrant(result.Version, expires)));
        var url = Url.RouteUrl("CaseReportPreviewContent", new { version = "1", caseId, reportId, fileId, proof });
        return Ok(new CaseReportPreviewDto(url!, expires.UtcDateTime, result.MediaType!));
    }

    [HttpGet("{reportId:guid}/files/{fileId:guid}/content", Name = "CaseReportPreviewContent")]
    [WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType(typeof(FileStreamResult), 200, "image/jpeg", "image/png", "image/webp")]
    [ProducesResponseType<ProblemDetails>(401)]
    [ProducesResponseType<ProblemDetails>(403)]
    [ProducesResponseType<ProblemDetails>(404)]
    [ProducesResponseType<ProblemDetails>(503)]
    public async Task<IActionResult> PreviewContent(Guid caseId, Guid reportId, Guid fileId, [FromQuery] string? proof,
        [FromServices] IDataProtectionProvider protection, [FromServices] RoadGuardSystem.API.Files.FrameThumbnailStore thumbnails,
        CancellationToken token, [FromQuery] bool thumbnail = false)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        if (string.IsNullOrEmpty(proof) || proof.Length > 2048) return Error(404, "not_found");
        CasePreviewGrant? grant;
        try
        {
            var payload = PreviewProtector(protection, actor, caseId, reportId, fileId).Unprotect(proof);
            grant = JsonSerializer.Deserialize<CasePreviewGrant>(payload);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return Error(404, "not_found"); }
        if (grant is null) return Error(404, "not_found");
        Task<CasePreviewResult> Read(CancellationToken ct, bool metadataOnly = false) =>
            service.PreviewAsync(actor, role, caseId, reportId, fileId, grant, ct, metadataOnly);
        var result = await Read(token, thumbnail);
        if (thumbnail)
        {
            if (result.Metadata is null) return Error(result.Status, result.Code!);
            var preview = await thumbnails.OpenAsync(result.Metadata, async ct => (await Read(ct)).Stream, token);
            try
            {
                var fresh = await Read(token, true);
                if (fresh.Metadata is null) return Error(fresh.Status, fresh.Code!);
                if (preview is null) return Error(503, "thumbnail_unavailable");
                Response.Headers.XContentTypeOptions = "nosniff";
                var response = File(preview, "image/webp");
                preview = null;
                return response;
            }
            finally
            {
                if (preview is not null) await preview.DisposeAsync();
            }
        }
        if (result.Stream is null) return Error(result.Status, result.Code!);
        Response.Headers.XContentTypeOptions = "nosniff";
        return File(result.Stream, result.MediaType!);
    }

    private static IDataProtector PreviewProtector(IDataProtectionProvider protection, Guid actor, Guid caseId,
        Guid reportId, Guid fileId) => protection.CreateProtector("RoadGuard.CaseReportPreview.v1",
            $"{actor:D}:{caseId:D}:{reportId:D}:{fileId:D}");

    [HttpGet("{reportId:guid}/evidence/{evidenceId:guid}/content")]
    [RoadGuardSystem.API.Authentication.WebCookieEligible]
    [Produces("image/jpeg", "image/png")]
    [ProducesResponseType(typeof(FileStreamResult), StatusCodes.Status200OK)]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status401Unauthorized, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status403Forbidden, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status404NotFound, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status409Conflict, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status412PreconditionFailed, "application/problem+json")]
    [ProducesResponseType(typeof(ProblemDetails), StatusCodes.Status503ServiceUnavailable, "application/problem+json")]
    public async Task<IActionResult> Download(Guid caseId, Guid reportId, Guid evidenceId,
        CancellationToken cancellationToken)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "auth_unauthorized");
        var result = await service.DownloadAsync(actor, role, caseId, reportId, evidenceId, cancellationToken);
        if (result.Status != 200 || result.Content is null) return Error(result.Status, result.Code!);
        Response.Headers.CacheControl = "private, no-store";
        Response.Headers.ETag = $"\"{result.Content.FileVersion}\"";
        return File(result.Content.Stream, result.Content.MediaType);
    }

    private bool Actor(out Guid actor, out UserRoleCode role)
    {
        role = UserRoleCode.Unknown;
        if (!Guid.TryParse(User.FindFirstValue(JwtRegisteredClaimNames.Sub), out actor)) return false;
        try { role = UserRoleCodeExtensions.FromDbCode(User.FindFirstValue("role") ?? ""); return role != UserRoleCode.Unknown; }
        catch (ArgumentOutOfRangeException) { return false; }
    }

    private ObjectResult Error(int status, string code)
    {
        var problem = new ProblemDetails
        {
            Status = status,
            Title = "Case report request failed",
            Detail = "The case report request could not be completed.",
            Instance = Request.Path
        };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = HttpContext.Items[CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString() ?? Guid.NewGuid().ToString();
        return new ObjectResult(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
