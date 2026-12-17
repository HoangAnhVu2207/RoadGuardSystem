using System.ComponentModel;
using System.Security.Cryptography;
using RoadGuardSystem.DTOs.Files;

namespace RoadGuardSystem.API.Files;

public sealed class FrameThumbnailStore(string rootPath) : IDisposable
{
    private const string Profile = "webp-640-q80-v1";
    private const long MaximumInputBytes = 64 * 1024 * 1024;
    private readonly string directory = Path.Combine(rootPath, "derived", "ai-frames", Profile);
    private readonly SemaphoreSlim encoder = new(1);

    public async Task<FileStream?> OpenAsync(FileMetadataResponseDto frame, Func<CancellationToken, Task<Stream?>> openSource,
        CancellationToken token)
    {
        if (frame.MediaType is not ("image/jpeg" or "image/png") ||
            frame.SizeBytes is <= 0 or > MaximumInputBytes || frame.ChecksumSha256.Length != 64 ||
            !frame.ChecksumSha256.All(char.IsAsciiHexDigit))
            return null;

        var checksum = frame.ChecksumSha256.ToLowerInvariant();
        var destination = Path.Combine(directory, checksum[..2], checksum + ".webp");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        try
        {
            if (!File.Exists(destination))
            {
                await encoder.WaitAsync(deadline.Token);
                try
                {
                    if (!File.Exists(destination) && !await EncodeAsync(frame, destination, openSource, deadline.Token))
                        return null;
                }
                finally
                {
                    encoder.Release();
                }
            }
            return File.OpenRead(destination);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException)
        {
            return null;
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return null;
        }
    }

    private static async Task<bool> EncodeAsync(FileMetadataResponseDto frame, string destination,
        Func<CancellationToken, Task<Stream?>> openSource, CancellationToken token)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
        var temporary = destination + "." + Guid.NewGuid().ToString("N");
        var png = frame.MediaType == "image/png";
        var image = temporary + (png ? ".png" : ".jpg");
        var webp = temporary + ".webp";
        try
        {
            await using (var input = await openSource(token))
            {
                if (input is null) return false;
                await using var staged = File.Create(image);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                int count;
                while ((count = await input.ReadAsync(buffer, token)) > 0)
                {
                    if (staged.Length + count > frame.SizeBytes) return false;
                    await staged.WriteAsync(buffer.AsMemory(0, count), token);
                    hash.AppendData(buffer, 0, count);
                }
                if (staged.Length != frame.SizeBytes ||
                    !Convert.ToHexString(hash.GetHashAndReset()).Equals(frame.ChecksumSha256, StringComparison.OrdinalIgnoreCase))
                    return false;
            }

            // Generated REAL frames are already oriented for inference. Resize without cropping.
            await MediaTool.RunAsync("ffmpeg",
                ["-nostdin", "-v", "error", "-protocol_whitelist", "file", "-f", "image2", "-c:v", png ? "png" : "mjpeg",
                    "-threads", "1", "-max_pixels", "40000000", "-noautorotate", "-i", image,
                    "-frames:v", "1", "-filter_threads", "1",
                    "-vf", "scale=w='min(640,iw)':h='min(640,ih)':force_original_aspect_ratio=decrease",
                    "-map_metadata", "-1", "-c:v", "libwebp", "-quality", "80", "-f", "webp", webp], token);
            if (!File.Exists(webp) || new FileInfo(webp).Length == 0) return false;
            try { File.Move(webp, destination); }
            catch (IOException) when (File.Exists(destination)) { /* Another process published the same profile. */ }
            return true;
        }
        finally
        {
            File.Delete(image);
            File.Delete(webp);
        }
    }

    public void Dispose() => encoder.Dispose();
}
