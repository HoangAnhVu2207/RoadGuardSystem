using System.Security.Cryptography;
using Microsoft.AspNetCore.Mvc;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Inspections;

namespace RoadGuardSystem.API.Files;

internal sealed record EvidenceImageSource(Guid FileId, string Hash, long Size, string Mime, string Version, string? ObjectKey)
{
    internal static EvidenceImageSource From(FieldTaskEvidenceFile file) =>
        new(file.FileId, file.Checksum, file.SizeBytes, file.MediaType, file.Checksum, file.ObjectKey);
}

[AttributeUsage(AttributeTargets.Method)]
internal sealed class ImagePreviewAttribute : Attribute;

internal static class EvidencePreview
{
    internal static bool Requested(HttpRequest request) => request.Query.ContainsKey("imagePreview");

    internal static async Task<IActionResult> ReadAsync(ControllerBase controller, EvidenceImageSource source,
        Func<CancellationToken, Task<IActionResult?>> revalidate, CancellationToken token,
        Func<CancellationToken, Task<Stream?>>? open = null)
    {
        var request = controller.Request;
        var response = controller.Response;
        response.Headers.CacheControl = "private, no-store";
        response.Headers.Remove("ETag");
        if (request.Query["imagePreview"].ToString() != "640")
            return Error(controller, 400, "invalid_image_preview");
        if (source.Mime is not ("image/jpeg" or "image/png"))
            return Error(controller, 404, "not_found");
        if (request.Query.TryGetValue("sourceVersion", out var pin) && pin.ToString() != source.Version)
            return Error(controller, 412, "concurrency_conflict");

        var services = controller.HttpContext.RequestServices;
        if (!services.GetRequiredService<IConfiguration>().GetValue("Features:EvidenceImagePreviewEnabled", true))
            return Error(controller, 503, "preview_unavailable");
        var store = services.GetRequiredService<EvidencePreviewStore>();
        var preview = await store.GetAsync(source, open ?? OpenAsync, token);
        if (preview is null)
        {
            response.Headers.RetryAfter = "3";
            return Error(controller, 503, "preview_unavailable");
        }

        // Access is scoped to the current request, including on cache hits.
        var denied = await revalidate(token);
        if (denied is not null) return denied;
        response.Headers.ETag = $"\"webp-{Convert.ToHexString(SHA256.HashData(preview))}\"";
        response.Headers.XContentTypeOptions = "nosniff";
        response.ContentLength = preview.Length;
        return controller.File(preview, "image/webp");

        async Task<Stream?> OpenAsync(CancellationToken ct) =>
            await services.GetRequiredService<IUploadRepository>().OpenFileAsync(source.ObjectKey!, ct);
    }

    private static ObjectResult Error(ControllerBase controller, int status, string code)
    {
        var problem = new ProblemDetails { Status = status, Title = "Image preview unavailable", Instance = controller.Request.Path };
        problem.Extensions["code"] = code;
        problem.Extensions["correlationId"] = controller.HttpContext.Items[RoadGuardSystem.API.Middlewares.CorrelationIdMiddleware.CorrelationIdItemKey]?.ToString();
        return new(problem) { StatusCode = status, ContentTypes = { "application/problem+json" } };
    }
}
