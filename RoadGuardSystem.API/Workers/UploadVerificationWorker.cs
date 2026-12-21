using RoadGuardSystem.Services.Files;
using RoadGuardSystem.Repositories.Files;
using System.Diagnostics;

namespace RoadGuardSystem.API.Workers;

public sealed class UploadVerificationWorker : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromSeconds(30);
    private static readonly Action<ILogger, Exception?> LogIterationFailure = LoggerMessage.Define(
        LogLevel.Error,
        new EventId(1, "UploadVerificationIterationFailed"),
        "Upload verification worker iteration failed.");
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<UploadVerificationWorker> _logger;
    private readonly IUploadVerificationSignal _signal;

    public UploadVerificationWorker(IServiceScopeFactory scopeFactory, ILogger<UploadVerificationWorker> logger,
        IUploadVerificationSignal signal)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _signal = signal;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var round = new UploadVerificationRound(PollInterval, TimeProvider.System);
        while (!stoppingToken.IsCancellationRequested)
        {
            var empty = false;
            var batch = Stopwatch.StartNew();
            round.RefreshCandidates();
            for (var attempt = 0; attempt < 20 && batch.Elapsed < TimeSpan.FromSeconds(2); attempt++)
            {
                var invoked = false;
                try
                {
                    using var scope = _scopeFactory.CreateScope();
                    var service = scope.ServiceProvider.GetRequiredService<IUploadService>();
                    invoked = true;
                    var status = await service.ProcessOneVerificationInRoundAsync(round, stoppingToken);
                    if (status == UploadPersistenceStatus.NotFound && !round.AttemptedCandidate) { empty = true; break; }
                }
                catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
                catch (Exception exception)
                {
                    LogIterationFailure(_logger, exception);
                    // Candidate failures already have their own cooldown. Only discovery/DI
                    // failure needs a whole-worker delay; otherwise >1 batch of poison rows
                    // could be retried from the front forever, starving healthy later rows.
                    if (!invoked || !round.AttemptedCandidate) { empty = true; break; }
                }
            }
            // Bound each sequential batch; rediscover new arrivals without a per-file poll gap.
            // A single large read can exceed the time budget; no unsafe parallel verifier is added.
            if (!empty) { await Task.Yield(); continue; }
            await _signal.WaitAsync(PollInterval, stoppingToken);
        }
    }
}
