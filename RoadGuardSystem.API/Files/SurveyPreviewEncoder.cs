using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.API.Files;

public sealed class SurveyPreviewEncoder
{
    // Input and output are both bounded; encode is serial and the spool is on persistent media.
    public const long MaximumInputBytes = 4L * 1024 * 1024 * 1024;
    private const long MinimumOutputBudgetBytes = 4L * 1024 * 1024;
    private const int MaximumTargetKbps = 18_000;

    public static async Task EncodeAsync(PreviewSource source, IUploadObjectStorage storage,
        VideoPreviewStore.Lease lease, CancellationToken token, AiVideoSrtExtractor? srtExtractor = null)
    {
        if (source.SizeBytes is <= 0 or > MaximumInputBytes) throw new InvalidDataException("preview_source_size");
        var maximumOutputBytes = Math.Max(MinimumOutputBudgetBytes, source.SizeBytes * 3 / 4);
        var volume = DriveInfo.GetDrives().Where(d => lease.Input.StartsWith(d.RootDirectory.FullName, StringComparison.Ordinal))
            .OrderByDescending(d => d.RootDirectory.FullName.Length).FirstOrDefault();
        if (volume is null || volume.AvailableFreeSpace < source.SizeBytes + maximumOutputBytes + 512L * 1024 * 1024)
            throw new IOException("Insufficient preview workspace.");

        await using (var read = await storage.OpenReadAsync(source.ObjectKey, token))
        await using (var write = new FileStream(lease.Input, FileMode.CreateNew, FileAccess.Write, FileShare.None))
        using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
        {
            var buffer = new byte[128 * 1024];
            int count;
            while ((count = await read.ReadAsync(buffer, token)) > 0)
            {
                if (write.Length + count > source.SizeBytes) throw new InvalidDataException("preview_source_integrity");
                await write.WriteAsync(buffer.AsMemory(0, count), token);
                hash.AppendData(buffer, 0, count);
            }
            if (write.Length != source.SizeBytes || !Convert.ToHexString(hash.GetHashAndReset()).Equals(source.Checksum, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("preview_source_integrity");
        }
        var original = await Probe(lease.Input, token);
        if (srtExtractor is not null)
            await srtExtractor.ExtractAsync(source.Id, source.Checksum, lease.Input,
                checked((int)Math.Round(1000 * (original.Start + original.Duration))), token);
        if (original.HasAudio) throw new InvalidDataException("preview_audio_policy_unset");
        var targetKbps = (int)Math.Clamp(Math.Round(source.SizeBytes * .004 / original.Duration), 1, MaximumTargetKbps);
        var peakKbps = targetKbps * 13 / 10;
        await MediaTool.RunAsync("ffmpeg", ["-nostdin", "-v", "error", "-protocol_whitelist", "file", "-f", "mov",
            "-copyts", "-start_at_zero", "-threads", "1", "-i", lease.Input,
            "-map", "0:v:0", "-an", "-sn", "-dn", "-map_metadata", "-1", "-map_chapters", "-1",
            "-filter_threads", "1", "-vf", "scale=w='min(1920,iw)':h='min(1080,ih)':force_original_aspect_ratio=decrease:force_divisible_by=2",
            "-c:v", "libx264", "-threads", "1", "-preset", "veryfast", "-pix_fmt", "yuv420p",
            "-b:v", Kbps(targetKbps), "-maxrate", Kbps(peakKbps), "-bufsize", Kbps(peakKbps * 2),
            "-force_key_frames", "expr:gte(t,n_forced*2)", "-fps_mode", "passthrough", "-movflags", "+faststart",
            "-fs", maximumOutputBytes.ToString(CultureInfo.InvariantCulture),
            "-f", "mp4", lease.Output], token);
        var preview = await Probe(lease.Output, token);
        var outputSize = new FileInfo(lease.Output).Length;
        if (preview.HasAudio || preview.StreamCount != 1 || preview.Codec != "h264" ||
            Math.Abs(preview.Start - original.Start) > .10 || Math.Abs(preview.Duration - original.Duration) > .10 ||
            outputSize >= maximumOutputBytes)
            throw new InvalidDataException("preview_timeline_or_format");
        if (outputSize >= source.SizeBytes) throw new InvalidDataException("preview_not_smaller");
        string sha;
        await using (var output = File.OpenRead(lease.Output))
            sha = Convert.ToHexString(await SHA256.HashDataAsync(output, token)).ToLowerInvariant();
        lease.Publish(checked((long)Math.Round(1000 * (preview.Start + preview.Duration))), sha);
    }

    private sealed record Media(double Start, double Duration, bool HasAudio, int StreamCount, string Codec);

    private static async Task<Media> Probe(string path, CancellationToken token)
    {
        var json = await MediaTool.RunAsync("ffprobe", ["-v", "error", "-protocol_whitelist", "file", "-f", "mov", "-show_entries",
            "format=start_time:stream=codec_type,codec_name,start_time,duration", "-of", "json", path], token);
        using var doc = JsonDocument.Parse(json);
        var streams = doc.RootElement.GetProperty("streams").EnumerateArray().ToArray();
        var video = streams.First(s => s.GetProperty("codec_type").GetString() == "video");
        var duration = Number(video, "duration");
        if (!double.IsFinite(duration) || duration <= 0) throw new InvalidDataException("preview_duration_unknown");
        var start = Number(video, "start_time") - Number(doc.RootElement.GetProperty("format"), "start_time");
        if (!double.IsFinite(start)) throw new InvalidDataException("preview_timeline_unknown");
        return new(start, duration, streams.Any(s => s.GetProperty("codec_type").GetString() == "audio"), streams.Length,
            video.GetProperty("codec_name").GetString()!);
    }

    private static double Number(JsonElement node, string key) => node.TryGetProperty(key, out var value)
        && double.TryParse(value.GetString(), NumberStyles.Float, CultureInfo.InvariantCulture, out var number) ? number : double.NaN;

    private static string Kbps(int value) => value.ToString(CultureInfo.InvariantCulture) + "k";
}
