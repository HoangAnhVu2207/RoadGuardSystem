using RoadGuardSystem.BusinessObjects.Reports;
using RoadGuardSystem.Services.Implementations.Defects;

namespace RoadGuardSystem.API.Workers;

public sealed class ReportDuplicateScanWorker(IServiceScopeFactory scopes, IConfiguration configuration,
    TimeProvider clock, ILogger<ReportDuplicateScanWorker> logger) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> IterationFailed = LoggerMessage.Define<string>(
        LogLevel.Error, new EventId(6411, "ReportDuplicateScanIterationFailed"), "Report duplicate queue iteration failed with {FailureType}.");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (configuration.GetValue<bool>(ReportDuplicateReview.FeatureKey))
                {
                    for (var i = 0; i < 4; i++)
                    {
                        await using var scope = scopes.CreateAsyncScope();
                        var scan = scope.ServiceProvider.GetRequiredService<ReportDuplicateScanService>();
                        if (!await scan.ProcessOneAsync(stoppingToken)) break;
                    }
                }
                await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { break; }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested)
            {
                IterationFailed(logger, error.GetType().Name, null);
                await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken);
            }
        }
    }
}
