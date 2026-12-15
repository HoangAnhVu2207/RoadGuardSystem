using System.Text;
using System.Text.RegularExpressions;

namespace RoadGuardSystem.Services.Processing.Worker;

internal sealed record DroneClipGpsAssessment(string State, string? Reason, IReadOnlyList<AiDroneInterval> Samples);

internal static class DroneClipGps
{
    internal const int MaximumSidecarBytes = 10 * 1024 * 1024;
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);

    public static DroneClipGpsAssessment AssessSidecar(AiWorkerVideoMetadata video, byte[] content)
        => Assess(video, content, false, MaximumSidecarBytes);

    public static DroneClipGpsAssessment AssessEmbedded(AiWorkerVideoMetadata video, AiVideoSrt extraction)
    {
        if (video is not { StartMs: int start, EndMs: int end })
            return Failure("SYSTEM_ERROR", "VIDEO_TIMELINE_UNAVAILABLE");

        return extraction.Outcome switch
        {
            "EXTRACTED_VALID" when extraction.VideoStartMs == start && extraction.VideoEndMs == end
                && extraction.Content is not null => Assess(video, extraction.Content, true, AiVideoTelemetry.MaximumSrtBytes),
            "EXTRACTED_VALID" => Failure("SYSTEM_ERROR", "VIDEO_TIMELINE_UNAVAILABLE"),
            "NO_SUBTITLE_STREAM" or "UNSUPPORTED_STREAM" or "INVALID_TELEMETRY" or "TELEMETRY_AMBIGUOUS"
                => Failure("SUPPLEMENT_REQUIRED", extraction.Outcome),
            _ => Failure("SYSTEM_RETRY", "EXTRACTION_FAILED")
        };
    }

    private static DroneClipGpsAssessment Assess(AiWorkerVideoMetadata video, byte[] content, bool embedded, int limit)
    {
        if (video is not { StartMs: int start, EndMs: int end } || start < 0 || end <= start || end > video.DurationMs)
            return Failure("SYSTEM_ERROR", "VIDEO_TIMELINE_UNAVAILABLE");
        if (content.Length is 0 || content.Length > limit)
            return Failure("SUPPLEMENT_REQUIRED", "INVALID_TELEMETRY");

        IReadOnlyList<AiDroneInterval> samples;
        try
        {
            samples = AiVideoTelemetry.ParseSrt(StrictUtf8.GetString(content), end, 0,
                trimFinalCueToVideo: embedded, maximumBytes: limit);
        }
        catch (Exception e) when (e is ArgumentException or RegexMatchTimeoutException)
        {
            return Failure("SUPPLEMENT_REQUIRED", "INVALID_TELEMETRY");
        }

        if (!AiVideoTelemetry.Covers(samples, start, end))
            return Failure("GPS_GAP", "GPS_COVERAGE_GAP");
        return new("PASSED", null, samples.Where(cue => cue.StartMs >= start).ToArray());
    }

    private static DroneClipGpsAssessment Failure(string state, string reason) => new(state, reason, []);
}
