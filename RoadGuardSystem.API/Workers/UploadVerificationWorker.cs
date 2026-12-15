using System.Diagnostics;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;

namespace RoadGuardSystem.API.Workers;

public sealed class UploadVerificationWorker : BackgroundService
{
    private const int DefaultPollIntervalSeconds = 5;
    private static readonly TimeSpan BatchDuration = TimeSpan.FromSeconds(2);
    private static readonly Action<ILogger, Exception?> LogIterationFailure = LoggerMessage.Define(
        LogLevel.Error, new EventId(1, "UploadVerificationIterationFailed"),
        "Upload verification worker iteration failed.");
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UploadVerificationWorker> _logger;
    private readonly TimeSpan _pollInterval;
    private readonly IUploadVerificationSignal _signal;

    public UploadVerificationWorker(IServiceScopeFactory scopeFactory, ILogger<UploadVerificationWorker> logger,
        IConfiguration configuration, IHostEnvironment environment, IUploadVerificationSignal signal)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _signal = signal;
        var seconds = environment.IsDevelopment()
            ? configuration.GetValue("UploadVerification:LocalPollSeconds", DefaultPollIntervalSeconds)
            : DefaultPollIntervalSeconds;
        _pollInterval = TimeSpan.FromSeconds(Math.Clamp(seconds, 1, DefaultPollIntervalSeconds));
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var round = new UploadVerificationRound(_pollInterval, TimeProvider.System);
        var sinceScan = Stopwatch.StartNew();
        while (!stoppingToken.IsCancellationRequested)
        {
            var batch = Stopwatch.StartNew();
            var needsWake = false;
            for (var attempt = 0; attempt < 20 && batch.Elapsed < BatchDuration; attempt++)
            {
                var invoked = false;
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<IUploadService>();
                    invoked = true;
                    await service.ProcessOneVerificationInRoundAsync(round, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception)
                {
                    LogIterationFailure(_logger, exception);
                    if (!invoked || !round.AttemptedCandidate)
                    {
                        // Back off on discovery or DI failure. Candidate failures continue the page.
                        needsWake = true;
                        sinceScan.Restart();
                        break;
                    }
                }

                if (!round.HasMore)
                {
                    needsWake = true;
                    break;
                }
            }

            if (!needsWake)
            {
                await Task.Yield();
                continue;
            }

            var hint = await _signal.WaitAsync(_pollInterval - sinceScan.Elapsed, stoppingToken);
            if (hint is { } uploadId)
            {
                round.Prioritize(uploadId);
            }
            else
            {
                round.RefreshCandidates();
                sinceScan.Restart();
            }
        }
    }
}
