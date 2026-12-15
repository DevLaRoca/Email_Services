using Mail.Api.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Mail.Api.Observability;

public sealed partial class StorageHealthCheck(IAttachmentStore store, ILogger<StorageHealthCheck> logger) : IHealthCheck
{
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        try
        {
            var root = store.RootPath;
            if (!Directory.Exists(root))
            {
                throw new DirectoryNotFoundException("La carpeta de adjuntos no existe");
            }

            var probe = Path.Combine(root, $".health-{Guid.NewGuid():N}.tmp");
            File.WriteAllBytes(probe, []);
            File.Delete(probe);
            return Task.FromResult(HealthCheckResult.Healthy());
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            // /health/ready es anónimo: la ruta y el detalle solo van al log.
            LogFailed(logger, ex);
            return Task.FromResult(HealthCheckResult.Unhealthy(data: new Dictionary<string, object> { ["error"] = "Carpeta de adjuntos no accesible" }));
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check de la carpeta de adjuntos falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
