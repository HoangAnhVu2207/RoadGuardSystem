using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.API.Files;
using RoadGuardSystem.Services.Files;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class UploadsController
{
    [Authorize, WebCookieEligible, HttpGet("files/{fileId:guid}/thumbnail/content")]
    [ProducesResponseType(typeof(FileResult), StatusCodes.Status200OK, "image/webp")]
    public async Task<IActionResult> ThumbnailContent(Guid fileId, [FromServices] FrameThumbnailStore thumbnails,
        CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!TryGetActor(out var actor, out var role))
            return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");

        var metadata = await _service.GetFileMetadataAsync(actor, role, fileId, UsesWebSession, token);
        if (metadata.Status == UploadServiceStatus.Forbidden)
            return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (metadata is not { FilePurpose: "AI_REAL_FRAME", File: { Status: "VERIFIED", MediaType: "image/jpeg" } frame })
            return ProblemResponse(404, ApiErrorCodes.FileNotFound, "AI frame not found");

        var thumbnail = await thumbnails.OpenAsync(frame, async ct =>
        {
            var original = await _service.DownloadAsync(actor, role, fileId, UsesWebSession, ct);
            if (original.FilePurpose == "AI_REAL_FRAME" && original.File?.Version == frame.Version)
                return original.Content;
            if (original.Content is { } content)
                await content.DisposeAsync();
            return null;
        }, token);

        try
        {
            var fresh = await _service.GetFileMetadataAsync(actor, role, fileId, UsesWebSession, token);
            if (fresh.FilePurpose != "AI_REAL_FRAME" || fresh.File is not { Status: "VERIFIED" } current ||
                current.Version != frame.Version)
            {
                if (thumbnail is not null) await thumbnail.DisposeAsync();
                return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
            }
            if (thumbnail is null)
                return ProblemResponse(503, "thumbnail_unavailable", "AI frame thumbnail unavailable");
            return File(thumbnail, "image/webp");
        }
        catch
        {
            if (thumbnail is not null) await thumbnail.DisposeAsync();
            throw;
        }
    }
}
