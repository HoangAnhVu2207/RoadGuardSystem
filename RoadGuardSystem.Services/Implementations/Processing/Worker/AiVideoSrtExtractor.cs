using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

[assembly: InternalsVisibleTo("RoadGuardSystem.UnitTests")]

namespace RoadGuardSystem.Services.Processing.Worker;

public sealed record AiVideoSrt(string Outcome, int? StreamIndex, string ExtractorVersion,
    string? Sha256 = null, long? Bytes = null, byte[]? Content = null, int? VideoEndMs = null,
    int? VideoStartMs = null, string? CoverageFailure = null);

/// <summary>Extracts embedded telemetry from a caller-verified private MP4 and caches it by source and extractor version.</summary>
public sealed class AiVideoSrtExtractor
{
    public const string Version = "be-ffmpeg-dji-v1";
    private const int MaximumProbeBytes = 32 * 1024;
    private const int MaximumCacheBytes = (AiVideoTelemetry.MaximumSrtBytes + 2) / 3 * 4 + 1024;
    private static readonly TimeSpan MaximumExtractionTime = TimeSpan.FromSeconds(45);
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static readonly HashSet<string> SupportedCodecs = new(StringComparer.Ordinal)
    {
        "mov_text", "subrip", "srt", "text", "ass", "ssa", "webvtt"
    };

    private readonly string _cacheRoot;
    private readonly string _ffprobe;
    private readonly string _ffmpeg;
    private readonly TimeSpan _extractionTime;
    private readonly Func<string, IReadOnlyList<string>, int, CancellationToken, Task<byte[]>> _runMediaTool;

    public AiVideoSrtExtractor(AiWorkerRuntimeOptions options, string? cacheRoot = null)
        : this(options, cacheRoot, RunMediaToolAsync) { }

    internal AiVideoSrtExtractor(AiWorkerRuntimeOptions options, string? cacheRoot,
        Func<string, IReadOnlyList<string>, int, CancellationToken, Task<byte[]>> runMediaTool)
    {
        _cacheRoot = Path.Combine(cacheRoot ?? options.TempRoot, "ai-video-srt", Version);
        _ffprobe = options.FfprobePath;
        _ffmpeg = options.FfmpegPath;
        _extractionTime = options.OperationTimeout > TimeSpan.Zero && options.OperationTimeout < MaximumExtractionTime
            ? options.OperationTimeout : MaximumExtractionTime;
        _runMediaTool = runMediaTool;
    }

    public Task<AiVideoSrt?> ReadAsync(Guid fileId, string sourceSha256, CancellationToken ct)
    {
        var sourceHash = ValidateSource(fileId, sourceSha256);
        return ReadCacheAsync(CachePath(fileId, sourceHash), fileId, sourceHash, ct);
    }

    public async Task<AiVideoSrt> ExtractAsync(Guid fileId, string sourceSha256, string stagedPath, int durationMs, CancellationToken ct)
    {
        var sourceHash = ValidateSource(fileId, sourceSha256);
        if (!Path.IsPathFullyQualified(stagedPath) || durationMs <= 0)
            throw new ArgumentException("A staged local video and its verified duration are required.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
        deadline.CancelAfter(_extractionTime);
        var path = CachePath(fileId, sourceHash);

        try
        {
            if (await ReadCacheAsync(path, fileId, sourceHash, deadline.Token) is { } cached && CanReuse(cached)) return cached;

            Directory.CreateDirectory(_cacheRoot);
            // Stable locks serialize preview and inference across processes. Each shard owns one scratch file.
            var shard = Path.Combine(_cacheRoot, fileId.ToString("N")[..2]);
            await using var lease = await LockCacheAsync(shard + ".lock", deadline.Token);
            if (await ReadCacheAsync(path, fileId, sourceHash, deadline.Token) is { } committed && CanReuse(committed)) return committed;

            var result = await ExtractCoreAsync(stagedPath, durationMs, ct, deadline.Token);
            using var saveDeadline = CancellationTokenSource.CreateLinkedTokenSource(ct);
            saveDeadline.CancelAfter(TimeSpan.FromSeconds(5));
            await WriteCacheAsync(shard + ".pending", path, new(fileId, sourceHash, result), saveDeadline.Token);
            return result;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failure("EXTRACTION_FAILED");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            ct.ThrowIfCancellationRequested();
            return Failure("EXTRACTION_FAILED");
        }
    }

    private async Task<AiVideoSrt> ExtractCoreAsync(string stagedPath, int durationMs, CancellationToken ct, CancellationToken deadline)
    {
        int? index = null;
        try
        {
            var probe = await _runMediaTool(_ffprobe, ["-v", "error", "-protocol_whitelist", "file", "-f", "mov",
                "-show_entries", "stream=index,codec_type,codec_name,start_time,duration:format=start_time", "-of", "json", stagedPath],
                MaximumProbeBytes, deadline);
            using var document = JsonDocument.Parse(probe);
            var streams = document.RootElement.GetProperty("streams").EnumerateArray().ToArray();
            var subtitles = streams.Where(s => PropertyText(s, "codec_type") == "subtitle").ToArray();
            if (subtitles.Length == 0) return Failure("NO_SUBTITLE_STREAM");

            var supported = subtitles.Where(s => SupportedCodecs.Contains(PropertyText(s, "codec_name") ?? "")).ToArray();
            if (supported.Length == 0) return Failure("UNSUPPORTED_STREAM");
            if (supported.Length > 1) return Failure("TELEMETRY_AMBIGUOUS");
            if (!supported[0].GetProperty("index").TryGetInt32(out var selected) || selected < 0)
                throw new InvalidDataException("Invalid subtitle stream index.");

            index = selected;
            var (trackStartMs, trackEndMs) = OriginalVideoTimeline(document.RootElement, streams, durationMs);
            var payload = await _runMediaTool(_ffmpeg, ["-nostdin", "-hide_banner", "-v", "error", "-protocol_whitelist", "file",
                "-f", "mov", "-threads", "1", "-i", stagedPath,
                "-map", $"0:{selected.ToString(CultureInfo.InvariantCulture)}", "-c:s", "srt", "-f", "srt", "pipe:1"],
                AiVideoTelemetry.MaximumSrtBytes, deadline);

            string? coverageFailure;
            try
            {
                var cues = AiVideoTelemetry.ParseSrt(StrictUtf8.GetString(payload), trackEndMs, 0, trimFinalCueToVideo: true);
                coverageFailure = trackStartMs is not { } start ? "VIDEO_TIMELINE_UNAVAILABLE" :
                    AiVideoTelemetry.Covers(cues, start, trackEndMs) ? null : "GPS_COVERAGE_GAP";
            }
            catch (Exception ex) when (ex is ArgumentException or RegexMatchTimeoutException)
            {
                return Failure("INVALID_TELEMETRY", index);
            }

            deadline.ThrowIfCancellationRequested();
            return new("EXTRACTED_VALID", index, Version, Hash(payload), payload.LongLength, payload, trackEndMs,
                trackStartMs, coverageFailure);
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return Failure("EXTRACTION_FAILED", index);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception or InvalidDataException
            or JsonException or KeyNotFoundException or InvalidOperationException or ArgumentOutOfRangeException or OverflowException)
        {
            ct.ThrowIfCancellationRequested();
            return Failure("EXTRACTION_FAILED", index);
        }
    }

    private static (int? Start, int End) OriginalVideoTimeline(JsonElement root, JsonElement[] streams, int fallbackDurationMs)
    {
        var video = streams.Single(s => PropertyText(s, "codec_type") == "video");
        if (!TryNumber(video, "duration", out var duration) || !TryNumber(video, "start_time", out var start) ||
            !root.TryGetProperty("format", out var format) || !TryNumber(format, "start_time", out var origin))
            return (null, fallbackDurationMs);

        // FFmpeg normalizes output to the container origin. A video stream can begin after that origin.
        var beginning = AiWorkerCoordinates.TimestampMilliseconds(start - origin);
        var end = AiWorkerCoordinates.TimestampMilliseconds(start - origin + duration);
        if (duration <= 0 || beginning < 0 || end <= beginning || end > fallbackDurationMs)
            throw new InvalidDataException("Invalid video track duration.");
        return (beginning, end);
    }

    private static string? PropertyText(JsonElement element, string name) =>
        element.TryGetProperty(name, out var property) && property.ValueKind == JsonValueKind.String ? property.GetString() : null;

    private static bool TryNumber(JsonElement element, string name, out decimal number) =>
        decimal.TryParse(PropertyText(element, name), NumberStyles.Float, CultureInfo.InvariantCulture, out number);

    private string CachePath(Guid sourceId, string sourceHash) => Path.Combine(_cacheRoot, $"{sourceId:N}-{sourceHash}.json");

    private static string ValidateSource(Guid fileId, string hash)
    {
        if (fileId == Guid.Empty || hash is null || hash.Length != 64 || hash.Any(c => !char.IsAsciiHexDigit(c)))
            throw new ArgumentException("An exact verified video identity and SHA-256 are required.");

        return hash.ToLowerInvariant();
    }

    private static async Task<AiVideoSrt?> ReadCacheAsync(string path, Guid fileId, string sourceHash, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            await using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete,
                bufferSize: 4096, useAsync: true);
            if (input.Length is <= 0 or > MaximumCacheBytes) return null;

            var entry = await JsonSerializer.DeserializeAsync<CacheEntry>(input, cancellationToken: ct);
            if (entry is null || entry.FileId != fileId || entry.SourceSha256 != sourceHash ||
                entry.Result is not { ExtractorVersion: Version } result || result.StreamIndex is < 0)
                return null;

            if (result.Outcome == "EXTRACTED_VALID")
                return result.StreamIndex is not null && result.Content is { Length: > 0 and <= AiVideoTelemetry.MaximumSrtBytes } payload &&
                    result.Bytes == payload.LongLength && result.Sha256 == Hash(payload) ? result : null;

            if (result.Content is not null || result.Bytes is not null || result.Sha256 is not null) return null;
            return result.Outcome switch
            {
                "NO_SUBTITLE_STREAM" or "UNSUPPORTED_STREAM" or "TELEMETRY_AMBIGUOUS" when result.StreamIndex is null => result,
                "INVALID_TELEMETRY" when result.StreamIndex is not null => result,
                "EXTRACTION_FAILED" => result,
                _ => null
            };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            ct.ThrowIfCancellationRequested();
            return null;
        }
    }

    private static async Task<FileStream> LockCacheAsync(string path, CancellationToken ct)
    {
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) { await Task.Delay(50, ct); }
        }
    }

    private static async Task WriteCacheAsync(string scratchPath, string targetPath, CacheEntry entry, CancellationToken ct)
    {
        try
        {
            await using (var output = new FileStream(scratchPath, FileMode.Create, FileAccess.Write, FileShare.None,
                bufferSize: 4096, useAsync: true))
            {
                await JsonSerializer.SerializeAsync(output, entry, cancellationToken: ct);
                await output.FlushAsync(ct);
            }

            ct.ThrowIfCancellationRequested();
            File.Move(scratchPath, targetPath, overwrite: true);
        }
        finally
        {
            try { File.Delete(scratchPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
    }

    private static async Task<byte[]> RunMediaToolAsync(string executable, IReadOnlyList<string> args, int maximumOutputBytes,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        foreach (var arg in args) start.ArgumentList.Add(arg);

        using var process = Process.Start(start) ?? throw new IOException("Media tool unavailable.");
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var cancel = stop.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { }
        });

        var output = ReadPipeAsync(process.StandardOutput.BaseStream, maximumOutputBytes, stop);
        var errors = ReadPipeAsync(process.StandardError.BaseStream, 4 * 1024, stop);
        await Task.WhenAll(output, errors, process.WaitForExitAsync(stop.Token));
        ct.ThrowIfCancellationRequested();
        if (process.ExitCode != 0) throw new InvalidDataException("Media tool failed.");
        return await output;
    }

    private static async Task<byte[]> ReadPipeAsync(Stream pipe, int limit, CancellationTokenSource stop)
    {
        using var output = new MemoryStream();
        var buffer = new byte[8192];
        try
        {
            int read;
            while ((read = await pipe.ReadAsync(buffer, stop.Token)) != 0)
            {
                if (output.Length + read > limit) throw new InvalidDataException("Media tool output limit exceeded.");
                output.Write(buffer, 0, read);
            }
            return output.ToArray();
        }
        catch
        {
            stop.Cancel();
            throw;
        }
    }

    private static bool CanReuse(AiVideoSrt cached) => cached.Outcome switch
    {
        "EXTRACTION_FAILED" => false,
        "EXTRACTED_VALID" => cached.VideoStartMs is >= 0 && cached.VideoEndMs > cached.VideoStartMs,
        _ => true
    };

    private static AiVideoSrt Failure(string outcome, int? index = null) => new(outcome, index, Version);

    private static string Hash(byte[] payload) => Convert.ToHexString(SHA256.HashData(payload)).ToLowerInvariant();

    private sealed record CacheEntry(Guid FileId, string SourceSha256, AiVideoSrt Result);
}
