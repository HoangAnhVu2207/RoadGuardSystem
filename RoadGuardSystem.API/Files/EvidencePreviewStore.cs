using System.ComponentModel;
using System.Diagnostics;
using System.Security.Cryptography;
using Microsoft.Extensions.Caching.Memory;
using RoadGuardSystem.BusinessObjects.Files;

namespace RoadGuardSystem.API.Files;

// No credentials, access decisions or source bytes are retained in this cache.
public sealed partial class EvidencePreviewStore(ILogger<EvidencePreviewStore> log) : IDisposable
{
    private readonly MemoryCache cache = new(new MemoryCacheOptions { SizeLimit = 24 * 1024 * 1024 });
    private readonly SemaphoreSlim admission = new(12);
    private readonly SemaphoreSlim encoder = new(1);

    internal async Task<byte[]?> GetAsync(EvidenceImageSource source, Func<CancellationToken, Task<Stream?>> open,
        CancellationToken token)
    {
        if (source.Size is <= 0 or > UploadAdmissionPolicy.PhotoMaxBytes ||
            source.Hash.Length != 64 || !source.Hash.All(char.IsAsciiHexDigit) ||
            source.Mime is not ("image/jpeg" or "image/png")) return null;
        if (cache.TryGetValue(source, out byte[]? bytes)) return bytes;
        if (!admission.Wait(0, token)) return null;
        try
        {
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(10));
            var ct = deadline.Token;
            await encoder.WaitAsync(ct);
            try
            {
                // Recheck after waiting so concurrent requests for one immutable file encode only once.
                if (cache.TryGetValue(source, out bytes)) return bytes;
                var start = Stopwatch.GetTimestamp();
                bytes = await EncodeAsync(source, open, ct);
                ct.ThrowIfCancellationRequested();
                if (bytes is null) return null;
                Generated(log,
                    Stopwatch.GetElapsedTime(start).TotalMilliseconds, source.Size, bytes.Length);
                cache.Set(source, bytes, new MemoryCacheEntryOptions().SetSize(bytes.Length + 512)
                    .SetAbsoluteExpiration(TimeSpan.FromMinutes(2)));
                return bytes;
            }
            finally { encoder.Release(); }
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested) { return null; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException
            or RoadGuardSystem.Repositories.Storage.FileStorageException)
        {
            Unavailable(log, e.GetType().Name);
            return null;
        }
        finally { admission.Release(); }
    }

    private static async Task<byte[]?> EncodeAsync(EvidenceImageSource source, Func<CancellationToken, Task<Stream?>> open,
        CancellationToken token)
    {
        var dir = Directory.CreateTempSubdirectory("rg-preview-");
        var png = source.Mime == "image/png";
        var input = Path.Combine(dir.FullName, png ? "source.png" : "source.jpg");
        var output = Path.Combine(dir.FullName, "small.webp");
        try
        {
            await using (var stream = await open(token))
            {
                if (stream is null) return null;
                await using var file = File.Create(input);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[65536];
                int count;
                while ((count = await stream.ReadAsync(buffer, token)) != 0)
                {
                    if (file.Length + count > source.Size) return null;
                    hash.AppendData(buffer, 0, count);
                    await file.WriteAsync(buffer.AsMemory(0, count), token);
                }
                if (file.Length != source.Size ||
                    !Convert.ToHexString(hash.GetHashAndReset()).Equals(source.Hash, StringComparison.OrdinalIgnoreCase))
                    return null;
            }

            // Force a single local image decoder. Keep autorotation, drop source metadata.
            await MediaTool.RunAsync("ffmpeg",
                ["-nostdin", "-v", "error", "-xerror", "-protocol_whitelist", "file", "-f", "image2",
                 "-pattern_type", "none", "-c:v", png ? "png" : "mjpeg", "-threads", "1",
                 "-max_pixels", "40000000", "-i", input, "-frames:v", "1", "-filter_threads", "1",
                 "-vf", "scale=w='min(640,iw)':h='min(640,ih)':force_original_aspect_ratio=decrease",
                 "-map_metadata", "-1", "-threads", "1", "-c:v", "libwebp", "-quality", "80", "-f", "webp", output], token);
            if (new FileInfo(output).Length is < 12 or > 2097152) return null;
            return await File.ReadAllBytesAsync(output, token);
        }
        finally
        {
            File.Delete(input);
            File.Delete(output);
            dir.Delete();
        }
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Image preview generated in {ElapsedMs} ms, {InputBytes} to {OutputBytes} bytes")]
    private static partial void Generated(ILogger logger, double elapsedMs, long inputBytes, int outputBytes);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Preview unavailable ({ErrorType})")]
    private static partial void Unavailable(ILogger logger, string errorType);

    public void Dispose()
    {
        cache.Dispose();
        encoder.Dispose();
        admission.Dispose();
    }
}
