using Mail.Api.Domain;
using Mail.Api.Storage;
using MimeKit;

namespace Mail.Api.Sending;

public sealed class MimeMessageFactory(IAttachmentStore store)
{
    /// Lanza AttachmentUnavailableException si un adjunto Disk no existe o es StorageKind.Report (ES-5).
    public MimeMessage Build(EmailMessage email, string fromAddress, string? fromName, TestModeResult routing)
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

        var builder = new BodyBuilder { HtmlBody = (routing.OriginalRecipientsNote ?? "") + email.Body };
        try
        {
            foreach (var attachment in email.Attachments)
            {
                if (attachment.StorageKind != AttachmentStorageKind.Disk)
                {
                    throw new AttachmentUnavailableException("Adjunto no disponible");
                }

                // MimeKit copia el contenido al agregar el adjunto: el archivo se cierra enseguida,
                // sin dejar el handle abierto hasta que el GC lo libere.
                using var stream = store.OpenRead(attachment.StorageRef)
                    ?? throw new AttachmentUnavailableException("Adjunto no disponible");
                var contentType = ContentType.TryParse(attachment.ContentType, out var parsed) ? parsed : new ContentType("application", "octet-stream");
                if (attachment.Inline)
                {
                    var resource = builder.LinkedResources.Add(attachment.FileName, stream, contentType);
                    resource.ContentId = attachment.ContentId;
                }
                else
                {
                    builder.Attachments.Add(attachment.FileName, stream, contentType);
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
