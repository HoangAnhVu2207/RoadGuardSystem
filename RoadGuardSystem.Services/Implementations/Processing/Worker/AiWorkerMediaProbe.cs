using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;

namespace RoadGuardSystem.Services.Processing.Worker;

public sealed record AiWorkerVideoMetadata(int Width, int Height, int DurationMs, int? StartMs = null, int? EndMs = null);
public interface IAiWorkerMediaProbe
{
    Task<AiWorkerVideoMetadata> ProbeAsync(string localFile, CancellationToken cancellationToken);
}

/// <summary>Reads actual media metadata; never infers duration from frame count or nominal FPS.</summary>
public sealed class AiWorkerMediaProbe(string ffprobePath, bool restrictToMp4 = false) : IAiWorkerMediaProbe
{
    public async Task<AiWorkerVideoMetadata> ProbeAsync(string localFile, CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(localFile)) throw new ArgumentException("A staged local media file is required.", nameof(localFile));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken); deadline.CancelAfter(TimeSpan.FromSeconds(45));
        var start = new ProcessStartInfo(ffprobePath) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (restrictToMp4)
            foreach (var arg in new[] { "-protocol_whitelist", "file", "-f", "mov" }) start.ArgumentList.Add(arg);
        var entries = "stream=width,height,start_time,duration:format=start_time,duration";
        if (restrictToMp4) entries += ":format_tags=major_brand";
        foreach (var arg in new[] { "-v", "error", "-select_streams", "v", "-show_entries", entries, "-of", "json", localFile }) start.ArgumentList.Add(arg);
        using var process = new Process { StartInfo = start };
        var started = false;
        try
        {
            if (!process.Start()) throw new IOException("MEDIA_PROBE_UNAVAILABLE");
            started = true;
            var output = ReadBoundedAsync(process.StandardOutput, 16 * 1024, deadline.Token);
            var errors = ReadBoundedAsync(process.StandardError, 4 * 1024, deadline.Token);
            await Task.WhenAll(output, errors, process.WaitForExitAsync(deadline.Token));
            if (process.ExitCode != 0) throw new InvalidDataException("INVALID_VIDEO_METADATA");
            return Parse(await output, restrictToMp4);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested) { throw new IOException("MEDIA_PROBE_TIMEOUT"); }
        catch (System.ComponentModel.Win32Exception) { throw new IOException("MEDIA_PROBE_UNAVAILABLE"); }
        finally { if (started && !process.HasExited) { process.Kill(entireProcessTree: true); await process.WaitForExitAsync(CancellationToken.None); } }
    }
    private static async Task<string> ReadBoundedAsync(StreamReader reader, int maximum, CancellationToken ct)
    {
        var result = new StringBuilder(); var buffer = new char[1024]; int read;
        while ((read = await reader.ReadAsync(buffer, ct)) != 0)
        {
            if (result.Length + read > maximum) throw new InvalidDataException("MEDIA_PROBE_OUTPUT_LIMIT"); result.Append(buffer, 0, read);
        }
        return result.ToString();
    }
    public static AiWorkerVideoMetadata Parse(string output)
        => Parse(output, false);

    private static AiWorkerVideoMetadata Parse(string output, bool restrictToMp4)
    {
        try
        {
            using var document = JsonDocument.Parse(output);
            // ffprobe's MOV demuxer also accepts QuickTime and 3GP containers.
            if (restrictToMp4 && document.RootElement.GetProperty("format").GetProperty("tags").GetProperty("major_brand").GetString()
                is not ("isom" or "iso2" or "iso3" or "iso4" or "iso5" or "iso6" or "iso7" or "iso8" or "iso9" or
                    "mp41" or "mp42" or "avc1" or "M4V " or "MSNV" or "dash"))
                throw new InvalidDataException("INVALID_VIDEO_METADATA");
            var streams = document.RootElement.GetProperty("streams");
            if (streams.GetArrayLength() != 1) throw new InvalidDataException("INVALID_VIDEO_METADATA");
            var width = streams[0].GetProperty("width").GetInt32(); var height = streams[0].GetProperty("height").GetInt32();
            var duration = document.RootElement.GetProperty("format").GetProperty("duration").GetString();
            if (!decimal.TryParse(duration, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var seconds) ||
                width is < 1 or > 16384 || height is < 1 or > 16384 || seconds <= 0 || seconds > int.MaxValue / 1000m)
                throw new InvalidDataException("INVALID_VIDEO_METADATA");
            var ms = AiWorkerCoordinates.TimestampMilliseconds(seconds);
            if (ms < 1) throw new InvalidDataException("INVALID_VIDEO_METADATA");
            var (startMs, endMs) = AiVideoSrtExtractor.OriginalVideoTimeline(document.RootElement, streams[0], ms);
            return new(width, height, ms, startMs, startMs.HasValue ? endMs : null);
        }
        catch (Exception e) when (e is JsonException or KeyNotFoundException or InvalidOperationException or FormatException or OverflowException)
        { throw new InvalidDataException("INVALID_VIDEO_METADATA"); }
    }
}
