using System.ComponentModel;
using System.Security.Cryptography;
using RoadGuardSystem.BusinessObjects.Files;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.Services.Implementations.Reports;

internal static class ReporterRepairImage
{
    internal static async Task<UploadServiceResult> ReadAsync(IUploadRepository uploads, Guid fileId, Guid photoId, CancellationToken ct)
    {
        var file = await uploads.GetFileMetadataAsync(fileId, ct);
        if (file is not { Purpose: "AFTER", Status: "VERIFIED" } ||
            file.MediaType is not ("image/jpeg" or "image/png") ||
            UploadAdmissionPolicy.MaximumBytes("AFTER", file.MediaType) is not long limit ||
            file.SizeBytes <= 0 || file.SizeBytes > limit)
            return new(UploadServiceStatus.NotFound);

        string? input = null;
        try
        {
            input = Path.GetTempFileName();
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(20));
            var token = timeout.Token;
            await using (var source = await uploads.OpenFileAsync(file.ObjectKey, token))
            await using (var target = File.OpenWrite(input))
            {
                using var digest = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[64 * 1024];
                int read;
                while ((read = await source.ReadAsync(buffer, token)) > 0)
                {
                    if (target.Length + read > file.SizeBytes) return new(UploadServiceStatus.Conflict);
                    digest.AppendData(buffer.AsSpan(0, read));
                    await target.WriteAsync(buffer.AsMemory(0, read), token);
                }
                if (target.Length != file.SizeBytes ||
                    !Convert.ToHexString(digest.GetHashAndReset()).Equals(file.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    return new(UploadServiceStatus.Conflict);
            }
            var codec = file.MediaType == "image/png" ? "png_pipe" : "jpeg_pipe";
            var jpeg = await AiVideoSrtExtractor.RunMediaToolAsync("ffmpeg",
                ["-nostdin", "-hide_banner", "-loglevel", "error", "-protocol_whitelist", "file,pipe",
                 "-f", codec, "-max_pixels", "25000000", "-threads", "1", "-i", input,
                 "-map_metadata", "-1", "-map_chapters", "-1", "-vf", "scale=w='min(1600,iw)':h='min(1600,ih)':force_original_aspect_ratio=decrease",
                 "-frames:v", "1", "-threads", "1", "-c:v", "mjpeg", "-f", "image2pipe", "pipe:1"], 8 * 1024 * 1024, token);
            if (jpeg.Length == 0) return new(UploadServiceStatus.Conflict);
            var checksum = Convert.ToHexString(SHA256.HashData(jpeg)).ToLowerInvariant();
            return new(UploadServiceStatus.Success, File: new(photoId, "VERIFIED", checksum, "image/jpeg", jpeg.Length, checksum),
                Content: new MemoryStream(jpeg, writable: false));
        }
        catch (InvalidDataException) { return new(UploadServiceStatus.Conflict); }
        catch (Exception error) when (error is IOException or FileStorageException or Win32Exception ||
            error is OperationCanceledException && !ct.IsCancellationRequested)
        {
            return new(UploadServiceStatus.StorageUnavailable);
        }
        finally
        {
            if (input is not null)
            {
                try { File.Delete(input); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }
    }
}
