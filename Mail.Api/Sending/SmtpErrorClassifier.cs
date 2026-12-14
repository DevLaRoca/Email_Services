using System.Net.Sockets;
using Mail.Api.Storage;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace Mail.Api.Sending;

internal sealed class AttachmentUnavailableException(string message) : Exception(message);

internal sealed class SendingConfigException(string message) : Exception(message);

public static class SmtpErrorClassifier
{
    public static (string Code, bool Transient) Classify(Exception ex)
    {
        for (var current = ex; current is not null; current = current.InnerException)
        {
            var result = ClassifyOne(current);
            if (result is not null)
            {
                return result.Value;
            }
        }

        return (SendCodes.Error, false);
    }

    private static (string Code, bool Transient)? ClassifyOne(Exception ex) => ex switch
    {
        AuthenticationException => (SendCodes.Auth, false),
        SslHandshakeException => (SendCodes.Config, false),
        SmtpCommandException { StatusCode: var status } when (int)status is >= 400 and <= 499 => (SendCodes.Temporary, true),
        SmtpCommandException { StatusCode: var status } when (int)status is >= 500 and <= 599 => (SendCodes.Rejected, false),
        TimeoutException or OperationCanceledException => (SendCodes.Timeout, true),
        SmtpProtocolException or IOException or SocketException or ServiceNotConnectedException => (SendCodes.Connection, true),
        ReportSourceUnavailableException => (SendCodes.AttachmentUnavailable, true),
        AttachmentUnavailableException => (SendCodes.AttachmentUnavailable, false),
        SendingConfigException => (SendCodes.Config, false),
        _ => null,
    };
}
