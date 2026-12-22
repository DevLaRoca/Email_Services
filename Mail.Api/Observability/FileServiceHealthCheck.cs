using Mail.Api.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

/// A lo sumo Degraded: sin File Service la API sigue aceptando correos sin adjuntos por fileId. El resultado se
/// guarda Health:FileServiceCacheSeconds para que un File Service caído no demore cada consulta.
public sealed partial class FileServiceHealthCheck(
    IFileServiceClient client,
    IOptions<HealthOptions> options,
    TimeProvider time,
    ILogger<FileServiceHealthCheck> logger) : IHealthCheck, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private HealthCheckResult? last;
    private DateTimeOffset lastAt;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (last is not null && time.GetUtcNow() - lastAt < TimeSpan.FromSeconds(options.Value.FileServiceCacheSeconds))
            {
                return last.Value;
            }

            var result = await RunProbeAsync(cancellationToken).ConfigureAwait(false);

            // ProbeAsync devuelve false también si quien consulta se desconecta: eso no se guarda como caída.
            cancellationToken.ThrowIfCancellationRequested();
            last = result;
            lastAt = time.GetUtcNow();
            return result;
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose() => gate.Dispose();

    private async Task<HealthCheckResult> RunProbeAsync(CancellationToken cancellationToken)
    {
        try
        {
            if (await client.ProbeAsync(cancellationToken).ConfigureAwait(false))
            {
                return HealthCheckResult.Healthy();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex);
        }

        return HealthCheckResult.Degraded(data: new Dictionary<string, object> { ["error"] = "File Service no disponible" });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check de File Service falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
