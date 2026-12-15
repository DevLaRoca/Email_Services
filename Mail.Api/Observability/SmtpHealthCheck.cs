using System.Diagnostics;
using Mail.Api.Sending;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Mail.Api.Observability;

public sealed partial class SmtpHealthCheck(
    ISmtpProbe probe,
    IOptions<SmtpOptions> smtp,
    IOptions<HealthOptions> options,
    TimeProvider time,
    ILogger<SmtpHealthCheck> logger) : IHealthCheck, IDisposable
{
    private readonly SemaphoreSlim gate = new(1, 1);
    private HealthCheckResult? last;
    private DateTimeOffset lastAt;

    public async Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(smtp.Value.Host))
        {
            return HealthCheckResult.Unhealthy(data: new Dictionary<string, object> { ["ms"] = 0L, ["error"] = "SMTP no configurado" });
        }

        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var cache = TimeSpan.FromSeconds(options.Value.SmtpCacheSeconds);
            if (last is not null && time.GetUtcNow() - lastAt < cache)
            {
                return last.Value;
            }

            var result = await RunProbeAsync(cancellationToken).ConfigureAwait(false);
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
        var timeout = TimeSpan.FromSeconds(Math.Max(1, options.Value.SmtpTimeoutSeconds));
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(timeout);
        var stopwatch = Stopwatch.StartNew();
        string? error = null;
        try
        {
            await probe.ProbeAsync(limit.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            error = $"Tiempo de espera agotado ({timeout.TotalSeconds:0} s)";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // /health/ready es anónimo: código y mensaje fijos; el detalle (host, usuario, respuesta) solo va al log.
            LogFailed(logger, ex);
            var code = SmtpErrorClassifier.Classify(ex).Code;
            error = $"{code}: {SendCodes.PublicMessage(code)}";
        }

        var data = new Dictionary<string, object> { ["ms"] = stopwatch.ElapsedMilliseconds };
        if (error is null)
        {
            return HealthCheckResult.Healthy(data: data);
        }

        data["error"] = error;
        return HealthCheckResult.Unhealthy(data: data);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Health check SMTP falló")]
    private static partial void LogFailed(ILogger logger, Exception ex);
}
