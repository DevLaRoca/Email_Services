using MimeKit;

namespace Mail.Api.Sending;

public interface ISmtpSender
{
    /// Envía el mensaje. Rechazos por destinatario (RCPT 5xx/4xx) NO lanzan: van en el resultado.
    /// Cualquier otro error lanza la excepción de MailKit/IO tal cual; la clasifica SmtpErrorClassifier.
    Task<SmtpSendResult> SendAsync(MimeMessage message, CancellationToken ct);

    /// Cierra la conexión que quedó abierta del lote, si hay. No lanza por errores del servidor.
    Task CloseAsync(CancellationToken ct);
}

public sealed record SmtpSendResult(IReadOnlyList<RejectedRecipient> Rejected, string? ServerResponse);

public sealed record RejectedRecipient(string Address, int StatusCode, string Response);
