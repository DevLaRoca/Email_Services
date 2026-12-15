using MailKit.Net.Smtp;
using Microsoft.Extensions.Options;

namespace Mail.Api.Sending;

public sealed class MailKitSmtpProbe(IOptions<SmtpOptions> options) : ISmtpProbe
{
    public async Task ProbeAsync(CancellationToken ct)
    {
        var smtp = options.Value;
        using var client = new SmtpClient { Timeout = smtp.TimeoutMs };
        await client.ConnectAsync(smtp.Host, smtp.Port, MailKitSmtpSender.ParseSecurity(smtp.Security), ct).ConfigureAwait(false);
        if (!string.IsNullOrEmpty(smtp.User))
        {
            await client.AuthenticateAsync(smtp.User, smtp.Password, ct).ConfigureAwait(false);
        }

        await client.NoOpAsync(ct).ConfigureAwait(false);
        await client.DisconnectAsync(true, ct).ConfigureAwait(false);
    }
}
