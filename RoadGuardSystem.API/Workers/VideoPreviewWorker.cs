using RoadGuardSystem.API.Files;
using RoadGuardSystem.Repositories.Storage;
using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.API.Workers;

public sealed class VideoPreviewWorker(IServiceScopeFactory scopes, VideoPreviewStore store,
    ILogger<VideoPreviewWorker> log) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogScanUnavailable =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, nameof(LogScanUnavailable)),
            "Preview scan unavailable ({Type}).");
    private static readonly Action<ILogger, Guid, string, Exception?> LogEncodeFailed =
        LoggerMessage.Define<Guid, string>(LogLevel.Warning, new EventId(2, nameof(LogEncodeFailed)),
            "Preview {FileId} failed ({Code}).");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await ScanAsync(stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception ex) { LogScanUnavailable(log, ex.GetType().Name, null); }
            await Task.Delay(TimeSpan.FromSeconds(30), stoppingToken);
        }
    }

    private async Task ScanAsync(CancellationToken token)
    {
        // The current verified file relation is the durable queue. A process restart can rescan it.
        await using var scope = scopes.CreateAsyncScope();
        var sources = scope.ServiceProvider.GetRequiredService<VideoPreviewSources>();
        var storage = scope.ServiceProvider.GetRequiredService<IUploadObjectStorage>();
        var srtExtractor = scope.ServiceProvider.GetRequiredService<AiVideoSrtExtractor>();
        const int pageSize = 64;
        for (var offset = 0; ; offset += pageSize)
        {
            var page = await sources.PageAsync(offset, pageSize, token);
            foreach (var source in page)
            {
                token.ThrowIfCancellationRequested();
                using var lease = store.TryStart(source.Id, source.Checksum);
                if (lease is null) continue;
                using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromMinutes(45));
                try { await SurveyPreviewEncoder.EncodeAsync(source, storage, lease, deadline.Token, source.IsDroneMission ? null : srtExtractor); }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                catch (Exception ex)
                {
                    var code = ex switch
                    {
                        InvalidDataException data when data.Message.StartsWith("preview_", StringComparison.Ordinal) => data.Message,
                        OperationCanceledException => "preview_timeout",
                        _ => "preview_encode_failed"
                    };
                    lease.Fail(code);
                    LogEncodeFailed(log, source.Id, code, null);
                }
            }
            if (page.Count < pageSize) break;
        }

        foreach (var (id, checksum) in store.Entries())
        {
            token.ThrowIfCancellationRequested();
            if (!await sources.ExistsAsync(id, checksum, token)) store.RemoveRetired(id, checksum);
        }
    }
}
