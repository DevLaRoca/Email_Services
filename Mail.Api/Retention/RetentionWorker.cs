using Mail.Api.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mail.Api.Retention;

public sealed partial class RetentionWorker(
    IServiceScopeFactory scopes,
    IOptions<RetentionOptions> options,
    TimeProvider timeProvider,
    ILogger<RetentionWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!options.Value.Enabled)
        {
            LogDisabled(logger);
            return;
        }

        try
        {
            while (!stoppingToken.IsCancellationRequested)
            {
                await Task.Delay(UntilNextRun(), timeProvider, stoppingToken).ConfigureAwait(false);
                try
                {
                    using var scope = scopes.CreateScope();
                    var db = scope.ServiceProvider.GetRequiredService<MailDbContext>();
                    await db.Database.OpenConnectionAsync(stoppingToken).ConfigureAwait(false);
                    try
                    {
                        if (!await RetentionLock.TryAcquireAsync(db, stoppingToken).ConfigureAwait(false))
                        {
                            LogSkipped(logger);
                            continue;
                        }

                        try
                        {
                            var result = await scope.ServiceProvider.GetRequiredService<RetentionJob>().RunAsync(stoppingToken).ConfigureAwait(false);
                            LogResult(logger, result.BodiesPurged, result.AttachmentsPurged, result.RecordsDeleted, result.OrphanFilesDeleted);
                        }
                        finally
                        {
                            await RetentionLock.ReleaseAsync(db, CancellationToken.None).ConfigureAwait(false);
                        }
                    }
                    finally
                    {
                        await db.Database.CloseConnectionAsync().ConfigureAwait(false);
                    }
                }
                catch (Exception ex) when (ex is not OperationCanceledException || !stoppingToken.IsCancellationRequested)
                {
                    LogError(logger, ex);
                }
            }
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
    }

    private TimeSpan UntilNextRun()
    {
        var zone = timeProvider.LocalTimeZone;
        var localNow = TimeZoneInfo.ConvertTime(timeProvider.GetUtcNow(), zone).DateTime;
        var hour = Math.Clamp(options.Value.RunAtHour, 0, 23);
        var next = localNow.Date.AddHours(hour);
        if (next <= localNow)
        {
            next = next.AddDays(1);
        }

        next = DateTime.SpecifyKind(next, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(next))
        {
            next = next.AddHours(1);
        }

        var nextUtc = new DateTimeOffset(TimeZoneInfo.ConvertTimeToUtc(next, zone), TimeSpan.Zero);
        var delay = nextUtc - timeProvider.GetUtcNow();
        return delay > TimeSpan.Zero ? delay : TimeSpan.FromMinutes(1);
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Limpieza de retención desactivada")]
    private static partial void LogDisabled(ILogger logger);

    [LoggerMessage(Level = LogLevel.Information, Message = "Limpieza de retención: cuerpos {Bodies}, adjuntos {Attachments}, registros {Records}, archivos huérfanos {Orphans}")]
    private static partial void LogResult(ILogger logger, int bodies, int attachments, int records, int orphans);

    [LoggerMessage(Level = LogLevel.Information, Message = "Retención en curso en otra instancia; se omite")]
    private static partial void LogSkipped(ILogger logger);

    [LoggerMessage(Level = LogLevel.Error, Message = "Error en la limpieza de retención; se reintenta mañana")]
    private static partial void LogError(ILogger logger, Exception exception);
}
