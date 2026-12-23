using Mail.Api.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

/// A lo sumo Degraded: sin File Service (o con su key rechazada) la API sigue aceptando correos sin adjuntos. El resultado se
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
        FileServiceProbe probe;
        try
        {
            probe = await client.ProbeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            LogFailed(logger, ex);
            probe = FileServiceProbe.Unavailable;
        }

        var error = probe switch
        {
            FileServiceProbe.Healthy => null,
            FileServiceProbe.KeyRejected => "FILESERVICE_AUTH: File Service rechazó la key (401). Revisar FileService:ApiKey",
            FileServiceProbe.ScopeMissing => "FILESERVICE_SCOPE: la key no tiene files:check-access (403)",
            _ => "File Service no disponible",
        };

        return error is null
            ? HealthCheckResult.Healthy()
            : HealthCheckResult.Degraded(data: new Dictionary<string, object> { ["error"] = error });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check de File Service falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
