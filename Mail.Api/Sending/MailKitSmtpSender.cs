using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Mail.Api.Sending;

/// Reusa una conexión SMTP durante un lote: el worker la cierra con CloseAsync al terminarlo.
/// Cualquier error descarta la conexión, así el siguiente correo abre una limpia y el error
/// queda registrado solo en el correo que lo provocó (EmailAttempt + log con su EmailId).
public sealed partial class MailKitSmtpSender(
    IOptions<SmtpOptions> options,
    TimeProvider timeProvider,
    ILogger<MailKitSmtpSender> logger) : ISmtpSender, IDisposable
{
    /// Una conexión ociosa más tiempo que esto se reabre: el servidor pudo cerrarla.
    private static readonly TimeSpan MaxIdle = TimeSpan.FromSeconds(30);

    private readonly SemaphoreSlim gate = new(1, 1);
    private SmtpClient? client;
    private int sentOnConnection;
    private DateTimeOffset lastUsed;

    public async Task<SmtpSendResult> SendAsync(MimeMessage message, CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var connection = await EnsureConnectedAsync(ct).ConfigureAwait(false);
            var request = new CollectingRequest(message);
            var response = await connection.SendAsync(FormatOptions.Default, request, ct).ConfigureAwait(false);
            sentOnConnection++;
            lastUsed = timeProvider.GetUtcNow();
            return new SmtpSendResult(request.Rejected, response.ResponseText);
        }
        catch (Exception ex)
        {
            LogConnectionDiscarded(logger, ex.GetType().Name, sentOnConnection);
            Discard();
            throw;
        }
        finally
        {
            gate.Release();
        }
    }

    public async Task CloseAsync(CancellationToken ct)
    {
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (client is null)
            {
                return;
            }

            try
            {
                if (client.IsConnected)
                {
                    await client.DisconnectAsync(true, ct).ConfigureAwait(false);
                }

                LogConnectionClosed(logger, sentOnConnection);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // El lote ya terminó y cada correo quedó guardado: un QUIT fallido no afecta a ninguno.
                LogCloseFailed(logger, ex.GetType().Name);
            }
            finally
            {
                Discard();
            }
        }
        finally
        {
            gate.Release();
        }
    }

    public void Dispose()
    {
        Discard();
        gate.Dispose();
    }

    private async Task<SmtpClient> EnsureConnectedAsync(CancellationToken ct)
    {
        if (client is not null && client.IsConnected && timeProvider.GetUtcNow() - lastUsed < MaxIdle)
        {
            return client;
        }

        Discard();
        var smtp = options.Value;
        var security = ParseSecurity(smtp.Security);
        var fresh = new SmtpClient { Timeout = smtp.TimeoutMs };
        try
        {
            await fresh.ConnectAsync(smtp.Host, smtp.Port, security, ct).ConfigureAwait(false);
            if (!string.IsNullOrEmpty(smtp.User))
            {
                await fresh.AuthenticateAsync(smtp.User, smtp.Password, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            fresh.Dispose();
            throw;
        }

        client = fresh;
        sentOnConnection = 0;
        lastUsed = timeProvider.GetUtcNow();
        LogConnectionOpened(logger, smtp.Host, smtp.Port);
        return fresh;
    }

    private void Discard()
    {
        client?.Dispose();
        client = null;
        sentOnConnection = 0;
    }

    internal static SecureSocketOptions ParseSecurity(string value) => value switch
    {
        "Auto" => SecureSocketOptions.Auto,
        "StartTls" => SecureSocketOptions.StartTls,
        "SslOnConnect" => SecureSocketOptions.SslOnConnect,
        "None" => SecureSocketOptions.None,
        _ => throw new SendingConfigException("Smtp:Security inválido"),
    };

    [LoggerMessage(Level = LogLevel.Debug, Message = "Conexión SMTP abierta con {Host}:{Port}")]
    private static partial void LogConnectionOpened(ILogger logger, string host, int port);

    [LoggerMessage(Level = LogLevel.Debug, Message = "Conexión SMTP cerrada tras {Count} correos")]
    private static partial void LogConnectionClosed(ILogger logger, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "Conexión SMTP descartada por {ErrorType} tras {Count} correos enviados en ella; el siguiente correo abre una nueva")]
    private static partial void LogConnectionDiscarded(ILogger logger, string errorType, int count);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo cerrar la conexión SMTP limpiamente: {ErrorType}")]
    private static partial void LogCloseFailed(ILogger logger, string errorType);

    private sealed class CollectingRequest(MimeMessage message) : SmtpSendRequest(message)
    {
        public List<RejectedRecipient> Rejected { get; } = [];

        public override void OnRecipientNotAccepted(MailboxAddress recipient, SmtpResponse response) =>
            Rejected.Add(new RejectedRecipient(recipient.Address, (int)response.StatusCode, response.ResponseText));
    }
}
