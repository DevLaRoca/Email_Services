using Mail.Api.Domain;
using Mail.Api.Storage;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Mail.Api.Sending;

public sealed class MimeMessageFactory(IOptions<LayoutOptions> layout)
{
    /// Lanza FileServiceException si File Service falla y AttachmentCorruptException si el sha256 descargado no coincide.
    public async Task<MimeMessage> BuildAsync(EmailMessage email, string fromAddress, string? fromName, TestModeResult routing,
        FileServiceBatchCache cache, CancellationToken ct)
    {
        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(fromName ?? "", fromAddress));
        foreach (var (address, kind) in routing.SendTo)
        {
            var mailbox = MailboxAddress.Parse(address);
            switch (kind)
            {
                case RecipientKind.To:
                    message.To.Add(mailbox);
                    break;
                case RecipientKind.Cc:
                    message.Cc.Add(mailbox);
                    break;
                default:
                    message.Bcc.Add(mailbox);
                    break;
            }
        }

        message.Subject = routing.Subject;

        var builder = new BodyBuilder { HtmlBody = EmailLayoutRenderer.Render(
            (routing.OriginalRecipientsNote ?? "") + email.Body, email.Layout, email.Signature, layout.Value.DefaultSignature) };
        try
        {
            foreach (var attachment in email.Attachments)
            {
                var tempPath = await cache.GetAsync(
                    Guid.Parse(attachment.StorageRef), attachment.Sha256 ?? "", attachment.SizeBytes, email.CorrelationId, ct).ConfigureAwait(false);
                var content = new FileStream(tempPath, FileMode.Open, FileAccess.Read, FileShare.Read, 81920, useAsync: true);

                // MimeKit copia el contenido al agregar el adjunto: el archivo se cierra enseguida,
                // sin dejar el handle abierto hasta que el GC lo libere.
                await using var stream = content;
                var contentType = ContentType.TryParse(attachment.ContentType, out var parsed) ? parsed : new ContentType("application", "octet-stream");
                if (attachment.Inline)
                {
                    var resource = builder.LinkedResources.Add(attachment.FileName, stream, contentType, ct);
                    resource.ContentId = attachment.ContentId;
                }
                else
                {
                    builder.Attachments.Add(attachment.FileName, stream, contentType, ct);
                }
            }

            message.Body = builder.ToMessageBody();
        }
        catch
        {
            message.Dispose();
            throw;
        }

        return message;
    }
}
