using System.Diagnostics;
using RoadGuardSystem.Repositories.Files;
using RoadGuardSystem.Services.Files;

namespace RoadGuardSystem.API.Workers;

public sealed class UploadVerificationWorker : BackgroundService
{
    private const int DefaultPollIntervalSeconds = 5;
    private static readonly Action<ILogger, Exception?> LogIterationFailure = LoggerMessage.Define(
        LogLevel.Error,
        new EventId(1, "UploadVerificationIterationFailed"),
        "Upload verification worker iteration failed.");
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UploadVerificationWorker> _logger;
    private readonly TimeSpan _pollInterval;
    private readonly UploadVerificationSignal _signal;

    public UploadVerificationWorker(IServiceScopeFactory scopeFactory, ILogger<UploadVerificationWorker> logger,
        IConfiguration configuration, IHostEnvironment environment, UploadVerificationSignal signal)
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
        var sinceScan = Stopwatch.StartNew();
        Guid? signaledId = null;
        while (!stoppingToken.IsCancellationRequested)
        {
            var round = new UploadVerificationRound(signaledId);
            do
            {
                var resolved = false;
                try
                {
                    await using var scope = _scopeFactory.CreateAsyncScope();
                    var service = scope.ServiceProvider.GetRequiredService<IUploadService>();
                    resolved = true;
                    await service.ProcessOneVerificationInRoundAsync(round, stoppingToken);
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception)
                {
                    LogIterationFailure(_logger, exception);
                    if (!resolved) break; // No candidate advanced. Retry on the next wakeup.
                }
            }
            while (round.HasMore && !stoppingToken.IsCancellationRequested);

            // New commits can wake an idle worker, but cannot push the next recovery scan back.
            if (signaledId is null) sinceScan.Restart();
            signaledId = await _signal.WaitAsync(_pollInterval - sinceScan.Elapsed, stoppingToken);
        }
    }
}
