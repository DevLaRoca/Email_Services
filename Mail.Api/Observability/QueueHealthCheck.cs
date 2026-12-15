using System.Diagnostics;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

public sealed partial class QueueHealthCheck(QueueStats stats, IOptions<HealthOptions> options, ILogger<QueueHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        try
        {
            var snapshot = await stats.ReadAsync(cancellationToken).ConfigureAwait(false);
            var data = new Dictionary<string, object>
            {
                ["ms"] = stopwatch.ElapsedMilliseconds,
                ["oldestPendingSeconds"] = snapshot.OldestPendingSeconds,
            };
            if (snapshot.OldestPendingSeconds > options.Value.QueueMaxAgeSeconds)
            {
                data["error"] = $"Hay correos sin enviar desde hace {snapshot.OldestPendingSeconds} s";
                return HealthCheckResult.Unhealthy(data: data);
            }

            return HealthCheckResult.Healthy(data: data);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            LogFailed(logger, ex);
            return HealthCheckResult.Unhealthy(data: new Dictionary<string, object>
            {
                ["ms"] = stopwatch.ElapsedMilliseconds,
                ["error"] = "No se pudo leer la cola en la base de datos",
            });
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check de cola falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
