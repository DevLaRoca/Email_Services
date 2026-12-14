using Mail.Api.Emails.Contracts;

namespace Mail.Api.Emails;

public interface IEmailService
{
    Task<EnqueueResult> EnqueueAsync(EmailCaller caller, string idempotencyKey, SendEmailRequest request,
        IReadOnlyList<IncomingFile> files, string? correlationId, CancellationToken ct);
    Task<EmailStatusResponse?> GetAsync(EmailCaller caller, Guid id, CancellationToken ct);
    Task<EmailSearchResponse> SearchAsync(EmailCaller caller, EmailSearchQuery query,
        IReadOnlyDictionary<string, string> metadataFilters, CancellationToken ct);
    Task<EmailStatusResponse?> RetryAsync(EmailCaller caller, Guid id, CancellationToken ct);
    Task<EmailStatusResponse?> CancelAsync(EmailCaller caller, Guid id, CancellationToken ct);
}

public sealed record EmailCaller(int ApiClientId, string SourceApp, bool IsAdmin);

public sealed record EnqueueResult(bool Created, Guid Id, EmailStatusResponse? Existing);

public sealed record IncomingFile(string FileName, string ContentType, long Length, Func<Stream> OpenReadStream);
