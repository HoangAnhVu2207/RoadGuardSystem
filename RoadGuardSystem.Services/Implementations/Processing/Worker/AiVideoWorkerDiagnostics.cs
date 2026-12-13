using Microsoft.Extensions.Logging;

namespace RoadGuardSystem.Services.Processing.Worker;

public enum AiVideoSourceStage { PrepareGps, RecordGpsFailure, CommitPreparation }

/// <summary>Logs diagnostic facts, never exception text, stacks or source payloads.</summary>
public static class AiVideoWorkerDiagnostics
{
    private static readonly Action<ILogger, Guid, Guid, string, string, string, int, Exception?> SourceFailure =
        LoggerMessage.Define<Guid, Guid, string, string, string, int>(LogLevel.Warning,
            new EventId(3, "AiRealSourceDeferred"),
            "REAL AI source deferred: dataset {DatasetId}, video {VideoId}, stage {Stage}, reason {Reason}, exception {ExceptionType}, HRESULT {HResult}.");
    private static readonly Action<ILogger, string, string, int, Exception?> IterationFailure =
        LoggerMessage.Define<string, string, int>(LogLevel.Warning, new EventId(1, "AiRealIterationFailed"),
            "REAL AI iteration failed: reason {Reason}, exception {ExceptionType}, HRESULT {HResult}; durable work remains eligible for recovery.");

    public static void LogSourceFailure(ILogger? logger, Guid datasetId, Guid videoId, AiVideoSourceStage stage, Exception error)
    {
        if (logger is null) return;
        var (reason, cause) = Describe(error);
        SourceFailure(logger, datasetId, videoId, stage.ToString(), reason, cause.GetType().FullName ?? cause.GetType().Name, cause.HResult, null);
    }

    public static void LogIterationFailure(ILogger logger, Exception error)
    {
        var (reason, cause) = Describe(error);
        IterationFailure(logger, reason, cause.GetType().FullName ?? cause.GetType().Name, cause.HResult, null);
    }

    private static (string Reason, Exception Cause) Describe(Exception error)
    {
        var reason = "UNEXPECTED_FAILURE";
        var cause = error;
        for (var depth = 0; depth < 8; depth++)
        {
            reason = cause.Message switch
            {
                "Released FT95 mapping is not ready." => "AI_MODEL_NOT_READY",
                "Active six-class catalog is not ready." => "AI_CLASS_CATALOG_NOT_READY",
                "Prepared GPS proof is required." => "GPS_PROOF_REQUIRED",
                "Prepared GPS proof mismatch." => "GPS_PROOF_MISMATCH",
                "Source scope changed." => "SOURCE_CHANGED",
                "Paired telemetry provenance changed." => "PAIRED_SOURCE_CHANGED",
                _ => reason
            };
            if (cause.InnerException is not { } inner) break;
            cause = inner;
        }
        return (reason, cause);
    }
}
