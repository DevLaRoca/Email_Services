using Microsoft.Extensions.Options;

namespace Mail.Api.Sending;

public sealed partial class EmailWorker(
    IServiceProvider services,
    IServiceScopeFactory scopes,
    ISmtpSender sender,
    IOptions<SendingOptions> sending,
    IOptions<SmtpOptions> smtp,
    TimeProvider timeProvider,
    ILogger<EmailWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!sending.Value.Enabled || string.IsNullOrWhiteSpace(smtp.Value.Host))
        {
            LogDisabled(logger);
            return;
        }

        FileServiceBatchCache.PrepareDirectory(logger);

        var poll = TimeSpan.FromSeconds(Math.Max(1, sending.Value.PollIntervalSeconds));
        var orphanEvery = TimeSpan.FromMinutes(Math.Max(1, sending.Value.OrphanMinutes));
        var lastRecovery = DateTimeOffset.MinValue;
        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                try
                {
                    // Al arrancar y luego cada OrphanMinutes, entre lotes (sin correos en vuelo de este worker):
                    // si un lote se cortó a la mitad, sus correos no esperan al próximo reinicio.
                    if (timeProvider.GetUtcNow() - lastRecovery >= orphanEvery)
                    {
                        using var recoveryScope = scopes.CreateScope();
                        await recoveryScope.ServiceProvider.GetRequiredService<EmailDispatcher>().RecoverOrphansAsync(stoppingToken).ConfigureAwait(false);
                        lastRecovery = timeProvider.GetUtcNow();
                    }

                    IReadOnlyList<Guid> ids;
                    using (var scope = scopes.CreateScope())
                    {
                        ids = await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().ClaimBatchAsync(stoppingToken).ConfigureAwait(false);
                    }

                    if (ids.Count == 0)
                    {
                        await Task.Delay(poll, timeProvider, stoppingToken).ConfigureAwait(false);
                        continue;
                    }

                    await ProcessBatchAsync(ids, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogLoopError(logger, ex);
                    await Task.Delay(poll, timeProvider, stoppingToken).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private async Task ProcessBatchAsync(IReadOnlyList<Guid> ids, CancellationToken stoppingToken)
    {
        await using var cache = ActivatorUtilities.CreateInstance<FileServiceBatchCache>(services);
        try
        {
            foreach (var id in ids)
            {
                try
                {
                    using var scope = scopes.CreateScope();
                    await scope.ServiceProvider.GetRequiredService<EmailDispatcher>().ProcessAsync(id, cache, stoppingToken).ConfigureAwait(false);
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    // Error fuera del envío (p. ej. la BD no responde al guardar): este correo queda Sending y
                    // lo devuelve a la cola la recuperación de huérfanos; el resto del lote sigue.
                    LogEmailError(logger, id, ex);
                }
            }
        }
        finally
        {
            await sender.CloseAsync(CancellationToken.None).ConfigureAwait(false);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Worker de envío desactivado")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado procesando el correo {EmailId}; se recupera como huérfano")]
    private static partial void LogEmailError(ILogger logger, Guid emailId, Exception exception);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error inesperado en el worker de envío")]
    private static partial void LogLoopError(ILogger logger, Exception exception);
}
