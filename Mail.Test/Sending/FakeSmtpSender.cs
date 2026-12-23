using Mail.Api.Sending;
using MimeKit;

namespace Mail.Test.Sending;

public sealed record SentMail(string Subject, IReadOnlyList<string> To, IReadOnlyList<string> Cc, IReadOnlyList<string> Bcc, string From, string? HtmlBody);

public sealed class FakeSmtpSender : ISmtpSender
{
    private readonly Queue<Func<SmtpSendResult>> behaviors = new();

    public List<SentMail> Sent { get; } = [];

    public int Closes { get; private set; }

    public Task CloseAsync(CancellationToken ct)
    {
        Closes++;
        return Task.CompletedTask;
    }

    public FakeSmtpSender Enqueue(SmtpSendResult result)
    {
        behaviors.Enqueue(() => result);
        return this;
    }

    public FakeSmtpSender EnqueueThrow(Exception exception)
    {
        behaviors.Enqueue(() => throw exception);
        return this;
    }

    public Task<SmtpSendResult> SendAsync(MimeMessage message, CancellationToken ct)
    {
        Sent.Add(new SentMail(
            message.Subject ?? string.Empty,
            message.To.Mailboxes.Select(m => m.Address).ToList(),
            message.Cc.Mailboxes.Select(m => m.Address).ToList(),
            message.Bcc.Mailboxes.Select(m => m.Address).ToList(),
            message.From.Mailboxes.Single().Address,
            message.HtmlBody));
        var result = behaviors.Count > 0 ? behaviors.Dequeue()() : new SmtpSendResult([], "250 OK");
        return Task.FromResult(result);
    }
}
