using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Net.Http.Headers;
using RoadGuardSystem.API.Authentication;
using RoadGuardSystem.API.Constants;
using RoadGuardSystem.API.Files;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.aBusinessObjects.Commons;

namespace RoadGuardSystem.API.Controllers;

public sealed partial class UploadsController
{
    [Authorize, WebCookieEligible, HttpGet("files/{fileId:guid}/preview")]
    public Task<IActionResult> Preview(Guid fileId, [FromServices] VideoPreviewSources sources, CancellationToken token)
        => ReadPreview(fileId, sources, false, false, token);

    [Authorize, WebCookieEligible, HttpGet("files/{fileId:guid}/preview/content")]
    public Task<IActionResult> PreviewContent(Guid fileId, [FromServices] VideoPreviewSources sources, CancellationToken token)
        => ReadPreview(fileId, sources, true, false, token);

    [Authorize, WebCookieEligible, HttpPost("files/{fileId:guid}/preview/retry")]
    public Task<IActionResult> RetryPreview(Guid fileId, [FromServices] VideoPreviewSources sources, CancellationToken token)
        => ReadPreview(fileId, sources, false, true, token);

    private async Task<IActionResult> ReadPreview(Guid fileId, VideoPreviewSources sources, bool content, bool retry, CancellationToken token)
    {
        Response.Headers.CacheControl = "private, no-store";
        if (!TryGetActor(out var actor, out var role)) return ProblemResponse(401, ApiErrorCodes.Unauthorized, "Unauthorized");
        if (retry && role is not (UserRoleCode.ProjectManager or UserRoleCode.Supervisor))
            return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        var result = await _service.GetFileMetadataAsync(actor, role, fileId, UsesWebSession, token);
        if (result.Status == UploadServiceStatus.Forbidden) return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
        if (result.File is not { Status: "VERIFIED" } file || !file.MediaType.StartsWith("video/", StringComparison.OrdinalIgnoreCase))
            return ProblemResponse(404, ApiErrorCodes.FileNotFound, "Video not found");

        var store = HttpContext.RequestServices.GetService<VideoPreviewStore>();
        var available = store != null && await sources.ExistsAsync(fileId, file.ChecksumSha256, token);
        if (available && retry) store!.Retry(fileId, file.ChecksumSha256);
        var state = available ? store!.Read(fileId, file.ChecksumSha256) : new VideoPreviewState("ABSENT");
        if (content)
        {
            if (state.Status != "READY") return ProblemResponse(409, "preview_not_ready", "Preview unavailable");
            var etag = new EntityTagHeaderValue($"\"{state.ChecksumSha256}\"");
            var match = Request.Headers.IfRange.Count == 0 ||
                (Request.Headers.IfRange.Count == 1 && Request.Headers.IfRange.ToString() == etag.ToString());
            Response.Headers.AcceptRanges = "bytes";
            if (match && Request.Headers.Range.Count > 0 && (Request.Headers.Range.Count != 1 ||
                !VideoByteRange.TryParse(Request.Headers.Range.ToString(), state.SizeBytes!.Value, out _, out _)))
            {
                Response.Headers.ETag = etag.ToString();
                Response.Headers.ContentRange = $"bytes */{state.SizeBytes}";
                return StatusCode(416);
            }
            var stream = new FileStream(store!.ContentPath(fileId, file.ChecksumSha256), FileMode.Open, FileAccess.Read,
                FileShare.Read | FileShare.Delete, 65536, FileOptions.Asynchronous);
            try
            {
                var fresh = await _service.GetFileMetadataAsync(actor, role, fileId, UsesWebSession, token);
                if (fresh.File is not { Status: "VERIFIED" } current || current.Version != file.Version ||
                    !await sources.ExistsAsync(fileId, current.ChecksumSha256, token))
                {
                    await stream.DisposeAsync();
                    return ProblemResponse(403, ApiErrorCodes.AccessForbidden, "Forbidden");
                }
                return File(stream, "video/mp4", null, null, etag, enableRangeProcessing: match);
            }
            catch { await stream.DisposeAsync(); throw; }
        }

        if (retry && !available) return ProblemResponse(409, "preview_unavailable", "Preview unavailable");
        return Ok(new
        {
            sourceVideoFileId = fileId,
            sourceChecksumSha256 = file.ChecksumSha256,
            profile = VideoPreviewStore.Profile,
            state.Status,
            state.DurationMs,
            state.SizeBytes,
            state.ChecksumSha256,
            state.ErrorCode,
            mediaType = state.Status == "READY" ? "video/mp4" : null,
            contentPath = state.Status == "READY" ? $"/api/v1/files/{fileId:D}/preview/content" : null
        });
    }
}
