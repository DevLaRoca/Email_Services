using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

public sealed partial class QueueStatsRefresher(
    IServiceScopeFactory scopes,
    MailMetrics metrics,
    IOptions<HealthOptions> options,
    TimeProvider timeProvider,
    ILogger<QueueStatsRefresher> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var every = TimeSpan.FromSeconds(Math.Max(1, options.Value.QueueStatsSeconds));
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    var snapshot = await scope.ServiceProvider.GetRequiredService<QueueStats>().ReadAsync(stoppingToken).ConfigureAwait(false);
                    metrics.SetQueue(snapshot);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogRefreshFailed(logger, ex);
                }

                await Task.Delay(every, timeProvider, stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo leer el estado de la cola para las métricas; se reintenta en la siguiente vuelta")]
    private static partial void LogRefreshFailed(ILogger logger, Exception exception);
}
