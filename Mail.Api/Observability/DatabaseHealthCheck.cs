using System.Diagnostics;
using Mail.Api.Data;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;

namespace Mail.Api.Observability;

public sealed partial class DatabaseHealthCheck(MailDbContext db, ILogger<DatabaseHealthCheck> logger) : IHealthCheck
{
    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        var stopwatch = Stopwatch.StartNew();
        string? error = null;
        try
        {
            if (!await db.Database.CanConnectAsync(cancellationToken).ConfigureAwait(false))
            {
                error = "No se pudo conectar a la base de datos";
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            // /health/ready es anónimo: el detalle (servidor, instancia, base) solo va al log.
            LogFailed(logger, ex);
            error = "No se pudo conectar a la base de datos";
        }

        var data = new Dictionary<string, object> { ["ms"] = stopwatch.ElapsedMilliseconds };
        if (error is null)
        {
            return HealthCheckResult.Healthy(data: data);
        }

        data["error"] = error;
        return HealthCheckResult.Unhealthy(data: data);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check de base de datos falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
