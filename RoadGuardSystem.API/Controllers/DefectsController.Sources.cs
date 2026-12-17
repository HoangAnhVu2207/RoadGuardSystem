using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Files;
using RoadGuardSystem.DTOs.Defects;
using RoadGuardSystem.Services.Defects;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class DefectsController
{
    private const string ProjectPath = "~/api/v{version:apiVersion}/projects/{projectId:guid}";
    private const string RoutePath = ProjectPath + "/routes/{routeId:guid}";
    private const string EvidencePath = ProjectPath + "/evidence/{fileId:guid}";

    [HttpGet("worklist"), WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType<RouteDefectPageDto>(200)]
    public async Task<IActionResult> Worklist(Guid projectId, [FromQuery] Guid routeId,
        [FromQuery] int limit = 50, [FromQuery] string? cursor = null, CancellationToken token = default)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        var result = await service.WorklistAsync(actor, role, projectId, routeId, limit, cursor, token);
        if (result.Value is null) return Error(result.Status, result.Code!);
        Response.Headers.ETag = $"\"{result.Value.Version}\"";
        Response.Headers.CacheControl = "private, no-store";
        return Ok(result.Value);
    }

    [HttpPost(RoutePath + "/source-decisions"), WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType<PointDecisionResultDto>(200)]
    public async Task<IActionResult> DecideSources(Guid projectId, Guid routeId, PointSourceDecisionDto request,
        CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        if (!Request.Headers.TryGetValue("Idempotency-Key", out var key) || !Request.Headers.ContainsKey("If-Match"))
            return Error(428, "precondition_required");
        var result = await service.DecideSourcesAsync(actor, role, projectId, routeId, request, key.ToString(),
            Request.Headers.IfMatch.ToString(), Correlation(), token);
        if (result.Value is null) return Error(result.Status, result.Code!);
        Response.Headers.ETag = $"\"{result.Value.Version}\"";
        return Ok(result.Value);
    }

    [HttpGet(RoutePath + "/density"), WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType<RouteDensityDto>(200)]
    public async Task<IActionResult> Density(Guid projectId, Guid routeId, [FromQuery] DateOnly from,
        [FromQuery] DateOnly to, CancellationToken token)
    {
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        var result = await service.DensityAsync(actor, role, projectId, routeId, from, to, token);
        Response.Headers.CacheControl = "private, no-store";
        return result.Value is null ? Error(result.Status, result.Code!) : Ok(result.Value);
    }

    [HttpGet(EvidencePath), WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType<ProjectPreviewDto>(200)]
    public async Task<IActionResult> Evidence(Guid projectId, Guid fileId, [FromQuery] Guid sourceId,
        [FromServices] IDataProtectionProvider provider, [FromServices] TimeProvider clock, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        var result = await service.EvidenceAsync(actor, role, projectId, sourceId, fileId, null, token);
        if (result.Version is null) return Error(result.Status, result.Code!);
        var expires = clock.GetUtcNow().AddMinutes(10);
        var proof = Protector(provider, actor, projectId, sourceId, fileId)
            .Protect(JsonSerializer.Serialize(new ProjectPreviewGrant(result.Version, expires)));
        var url = Url.RouteUrl("ProjectEvidenceContent", new { version = "1", projectId, fileId, sourceId, proof });
        return Ok(new ProjectPreviewDto(url!, expires.UtcDateTime, result.MediaType!));
    }

    [HttpGet(EvidencePath + "/content", Name = "ProjectEvidenceContent")]
    [WebCookieEligible, AuthenticationChallengeCode("unauthenticated")]
    [ProducesResponseType(typeof(FileStreamResult), 200, "image/jpeg", "image/png", "image/webp")]
    public async Task<IActionResult> EvidenceContent(Guid projectId, Guid fileId, [FromQuery] Guid sourceId,
        [FromQuery] string? proof, [FromServices] IDataProtectionProvider provider,
        [FromServices] FrameThumbnailStore thumbnails, CancellationToken token, [FromQuery] bool thumbnail = false)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!Actor(out var actor, out var role)) return Error(401, "unauthenticated");
        if (string.IsNullOrEmpty(proof) || proof.Length > 2048) return Error(404, "not_found");
        ProjectPreviewGrant? grant;
        try
        {
            var payload = Protector(provider, actor, projectId, sourceId, fileId).Unprotect(proof);
            grant = JsonSerializer.Deserialize<ProjectPreviewGrant>(payload);
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException) { return Error(404, "not_found"); }
        if (grant is null) return Error(404, "not_found");
        Response.Headers.XContentTypeOptions = "nosniff";
        Task<ProjectEvidenceRead> Read(CancellationToken ct, bool metadataOnly = false) =>
            service.EvidenceAsync(actor, role, projectId, sourceId, fileId, grant, ct, metadataOnly);

        var result = await Read(token, metadataOnly: thumbnail);
        if (!thumbnail)
            return result.Stream is null ? Error(result.Status, result.Code!) : File(result.Stream, result.MediaType!);
        if (result.Metadata is null) return Error(result.Status, result.Code!);

        var preview = await thumbnails.OpenAsync(result.Metadata, async ct => (await Read(ct)).Stream, token);
        try
        {
            // Recheck the grant, source version and current project authority even on cache hits.
            var fresh = await Read(token, metadataOnly: true);
            if (fresh.Metadata is null) return Error(fresh.Status, fresh.Code!);
            if (preview is null) return Error(503, "thumbnail_unavailable");
            var response = File(preview, "image/webp");
            preview = null;
            return response;
        }
        finally
        {
            if (preview is not null) await preview.DisposeAsync();
        }
    }

    private static IDataProtector Protector(IDataProtectionProvider provider, Guid actor, Guid project, Guid source, Guid file)
        => provider.CreateProtector("RoadGuard.ProjectEvidence.v1", $"{actor:D}:{project:D}:{source:D}:{file:D}");
}
