using RoadGuardSystem.Services.Processing.Worker;

namespace RoadGuardSystem.API.Workers;

public sealed class DroneClipGpsWorker(IServiceScopeFactory scopes, ILogger<DroneClipGpsWorker> logger, TimeProvider clock) : BackgroundService
{
    private static readonly Action<ILogger, string, Exception?> LogIterationFailure =
        LoggerMessage.Define<string>(LogLevel.Warning, new EventId(1, nameof(LogIterationFailure)),
            "Drone GPS processing will retry ({ExceptionType}).");

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using (var readiness = scopes.CreateScope())
            _ = readiness.ServiceProvider.GetRequiredService<DroneClipGpsCoordinator>();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                if (await scope.ServiceProvider.GetRequiredService<DroneClipGpsCoordinator>().TickAsync(stoppingToken))
                    continue;
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested) { return; }
            catch (Exception error) { LogIterationFailure(logger, error.GetType().Name, null); }
            await Task.Delay(TimeSpan.FromSeconds(5), clock, stoppingToken);
        }
    }
}
