using System.Diagnostics;
using System.Globalization;
using MailKit.Net.Smtp;
using Mail.Api.Data;
using Mail.Api.Domain;
using Mail.Api.Observability;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Serilog.Context;

namespace Mail.Api.Sending;

public sealed partial class EmailDispatcher(
    MailDbContext db,
    ISmtpSender sender,
    MimeMessageFactory factory,
    SendThrottle throttle,
    IOptions<SmtpOptions> smtpOptions,
    IOptions<SendingOptions> sendingOptions,
    IOptions<TestModeOptions> testModeOptions,
    IHostEnvironment environment,
    TimeProvider timeProvider,
    MailMetrics metrics,
    ILogger<EmailDispatcher> logger)
{
    private const string ClaimSql = """
        DECLARE @lock int;
        EXEC @lock = sp_getapplock @Resource = N'mail-services:claim', @LockMode = N'Exclusive', @LockOwner = N'Transaction', @LockTimeout = 10000;
        IF @lock < 0 THROW 51000, N'No se obtuvo el candado de reclamo', 1;

        DECLARE @take int = @batch;
        IF @max > 0
        BEGIN
            DECLARE @used int =
                  (SELECT COUNT(*) FROM mail.EmailMessage WHERE Status = 'Sending')
                + (SELECT COUNT(*) FROM mail.EmailAttempt WHERE StartedAt >= DATEADD(SECOND, -60, SYSUTCDATETIME()));
            SET @take = CASE WHEN @max - @used < 0 THEN 0 WHEN @max - @used < @batch THEN @max - @used ELSE @batch END;
        END;

        WITH next AS (
            SELECT TOP (@take) EmailId, Status, SendingStartedAt, Attempts
            FROM mail.EmailMessage WITH (UPDLOCK, READPAST, ROWLOCK)
            WHERE Status = 'Queued' AND NextAttemptAt <= SYSUTCDATETIME()
            ORDER BY Priority, NextAttemptAt)
        UPDATE next SET Status = 'Sending', SendingStartedAt = SYSUTCDATETIME(), Attempts = Attempts + 1
        OUTPUT inserted.EmailId AS [Value];
        """;

    public async Task<int> RecoverOrphansAsync(CancellationToken ct)
    {
        var limit = Now().AddMinutes(-sendingOptions.Value.OrphanMinutes);
        var count = await db.EmailMessages
            .Where(e => e.Status == EmailStatus.Sending && e.SendingStartedAt < limit)
            .ExecuteUpdateAsync(s => s
                .SetProperty(e => e.Status, EmailStatus.Queued)
                .SetProperty(e => e.SendingStartedAt, (DateTime?)null), ct).ConfigureAwait(false);
        if (count > 0)
        {
            LogOrphans(logger, count);
        }

        return count;
    }

    public async Task<IReadOnlyList<Guid>> ClaimBatchAsync(CancellationToken ct)
    {
        await using var transaction = await db.Database.BeginTransactionAsync(ct).ConfigureAwait(false);
        var ids = await db.Database.SqlQueryRaw<Guid>(
                ClaimSql,
                new SqlParameter("batch", sendingOptions.Value.BatchSize),
                new SqlParameter("max", sendingOptions.Value.MaxPerMinute))
            .ToListAsync(ct).ConfigureAwait(false);
        await transaction.CommitAsync(ct).ConfigureAwait(false);
        return ids;
    }

    public async Task ProcessAsync(Guid emailId, FileServiceBatchCache cache, CancellationToken ct)
    {
        var email = await db.EmailMessages
            .Include(e => e.Recipients)
            .Include(e => e.Attachments)
            .Include(e => e.ApiClient)
            .SingleOrDefaultAsync(e => e.EmailId == emailId, ct).ConfigureAwait(false);
        if (email is null || email.Status != EmailStatus.Sending)
        {
            return;
        }

        using (LogContext.PushProperty("EmailId", emailId))
        using (LogContext.PushProperty("CorrelationId", email.CorrelationId))
        {
            await throttle.WaitAsync(ct).ConfigureAwait(false);

            // Fuera del try de envío: un error de BD aquí no es un fallo del correo. Sube al worker, que lo
            // registra y sigue; el correo queda Sending y lo devuelve a la cola la recuperación de huérfanos.
            if (!await RenewClaimAsync(email, ct).ConfigureAwait(false))
            {
                return;
            }

            var startedAt = Now();
            var stopwatch = Stopwatch.StartNew();
            var elapsedMs = 0;
            try
            {
                var (fromAddress, fromName) = ResolveSender(email);
                email.FromAddress = fromAddress;
                email.FromName = fromName;

                var pending = email.Recipients.Where(r => r.Status == RecipientStatus.Pending).ToList();
                var routing = TestModeRewriter.Apply(
                    testModeOptions.Value, environment.EnvironmentName, email.Subject,
                    pending.Select(r => (r.Address, r.Kind)).ToList());
                if (routing.Active)
                {
                    email.TestModeActive = true;
                }

                stopwatch.Restart();
                using var message = await factory.BuildAsync(email, fromAddress, fromName, routing, cache, ct).ConfigureAwait(false);
                var result = await sender.SendAsync(message, ct).ConfigureAwait(false);
                stopwatch.Stop();
                elapsedMs = (int)stopwatch.ElapsedMilliseconds;
                ApplySuccess(email, pending, routing, result, startedAt, elapsedMs);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                stopwatch.Stop();
                elapsedMs = (int)stopwatch.ElapsedMilliseconds;
                ApplyFailure(email, ex, startedAt, elapsedMs);
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            RecordMetrics(email, elapsedMs);
        }
    }

    private void RecordMetrics(EmailMessage email, int elapsedMs)
    {
        metrics.SendDuration(elapsedMs);
        switch (email.Status)
        {
            case EmailStatus.Sent or EmailStatus.PartiallySent:
                metrics.Sent(email.SourceApp);
                break;
            case EmailStatus.Failed:
                metrics.Failed(email.SourceApp, email.LastErrorCode ?? SendCodes.Error);
                break;
        }
    }

    /// Renueva SendingStartedAt justo antes de enviar, con la concurrencia optimista de RowVersion:
    /// si otra instancia ya lo devolvió a la cola como huérfano (o lo tomó), el guardado falla y no se envía.
    /// Así OrphanMinutes se cuenta desde el inicio de cada envío y no desde que se reclamó el lote.
    private async Task<bool> RenewClaimAsync(EmailMessage email, CancellationToken ct)
    {
        email.SendingStartedAt = Now();
        try
        {
            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            return true;
        }
        catch (DbUpdateConcurrencyException)
        {
            LogClaimLost(logger, email.EmailId);
            return false;
        }
    }

    private static string? Truncate(string? value, int max) => value is not null && value.Length > max ? value[..max] : value;

    private DateTime Now() => timeProvider.GetUtcNow().UtcDateTime;

    private (string Address, string? Name) ResolveSender(EmailMessage email)
    {
        if (!string.IsNullOrWhiteSpace(email.ApiClient.FromAddress))
        {
            return (email.ApiClient.FromAddress, email.ApiClient.FromName);
        }

        var smtp = smtpOptions.Value;
        if (!string.IsNullOrWhiteSpace(smtp.FromAddress))
        {
            return (smtp.FromAddress, string.IsNullOrWhiteSpace(smtp.FromName) ? null : smtp.FromName);
        }

        throw new SendingConfigException("Remitente sin configurar");
    }

    private void ApplySuccess(EmailMessage email, List<EmailRecipient> pending, TestModeResult routing, SmtpSendResult result, DateTime startedAt, int elapsedMs)
    {
        var hadRejections = false;
        if (routing.Active)
        {
            var redirect = routing.SendTo.Select(r => r.Address).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var rejected = result.Rejected.FirstOrDefault(r => redirect.Contains(r.Address));
            foreach (var recipient in pending)
            {
                if (rejected is null)
                {
                    recipient.Status = RecipientStatus.Sent;
                    recipient.SmtpStatus = "modo prueba: redirigido";
                }
                else
                {
                    recipient.Status = RecipientStatus.Rejected;
                    recipient.SmtpStatus = RejectionText(rejected);
                }
            }

            hadRejections = rejected is not null;
        }
        else
        {
            var rejections = result.Rejected.GroupBy(r => r.Address, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
            foreach (var recipient in pending)
            {
                if (rejections.TryGetValue(recipient.Address, out var rejected))
                {
                    recipient.Status = RecipientStatus.Rejected;
                    recipient.SmtpStatus = RejectionText(rejected);
                    hadRejections = true;
                }
                else
                {
                    recipient.Status = RecipientStatus.Sent;
                }
            }
        }

        email.Status = hadRejections ? EmailStatus.PartiallySent : EmailStatus.Sent;
        email.SentAt = Now();
        email.SendingStartedAt = null;
        email.LastErrorCode = hadRejections ? SendCodes.Rejected : null;
        email.LastErrorMessage = hadRejections ? SendCodes.PublicMessage(SendCodes.Rejected) : null;
        if (email.Sensitive)
        {
            email.Body = null;
        }

        email.AttemptsLog.Add(new EmailAttempt
        {
            StartedAt = startedAt,
            ElapsedMs = elapsedMs,
            Result = hadRejections ? AttemptResult.PartiallySent : AttemptResult.Sent,
            SmtpStatus = Truncate(result.ServerResponse, 100),
        });
    }

    private static string RejectionText(RejectedRecipient rejected) =>
        Truncate(string.Create(CultureInfo.InvariantCulture, $"{rejected.StatusCode} {rejected.Response}"), 100)!;

    private void ApplyFailure(EmailMessage email, Exception ex, DateTime startedAt, int elapsedMs)
    {
        var (code, transient) = SmtpErrorClassifier.Classify(ex);
        var delay = transient ? RetryPolicy.NextDelay(email.Attempts) : null;
        if (delay is not null)
        {
            email.Status = EmailStatus.Queued;
            email.NextAttemptAt = Now().Add(delay.Value);
            email.SendingStartedAt = null;
            LogTransient(logger, email.EmailId, email.SourceApp, email.CorrelationId, code);
        }
        else
        {
            email.Status = EmailStatus.Failed;
            email.SendingStartedAt = null;
            LogPermanent(logger, email.EmailId, email.SourceApp, email.CorrelationId, code);
        }

        email.LastErrorCode = code;
        email.LastErrorMessage = SendCodes.PublicMessage(code);
        email.AttemptsLog.Add(new EmailAttempt
        {
            StartedAt = startedAt,
            ElapsedMs = elapsedMs,
            Result = delay is not null ? AttemptResult.TransientError : AttemptResult.PermanentError,
            ErrorCode = code,
            ErrorMessage = Truncate(ex.Message, 2000),
            SmtpStatus = ex is SmtpCommandException command ? ((int)command.StatusCode).ToString(CultureInfo.InvariantCulture) : null,
        });
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "Correo {EmailId} ya no es de este worker (otra instancia lo recuperó como huérfano); no se envía")]
    private static partial void LogClaimLost(ILogger logger, Guid emailId);

    [LoggerMessage(Level = LogLevel.Information, Message = "Correos huérfanos devueltos a la cola: {Count}")]
    private static partial void LogOrphans(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Fallo transitorio de envío {EmailId} de {SourceApp} (correlación {CorrelationId}): {Code}")]
    private static partial void LogTransient(ILogger logger, Guid emailId, string sourceApp, string? correlationId, string code);

    [LoggerMessage(Level = LogLevel.Error, Message = "Fallo permanente de envío {EmailId} de {SourceApp} (correlación {CorrelationId}): {Code}")]
    private static partial void LogPermanent(ILogger logger, Guid emailId, string sourceApp, string? correlationId, string code);
}
