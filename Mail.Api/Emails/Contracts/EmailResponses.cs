using System.Text.Json;

namespace Mail.Api.Emails.Contracts;

public sealed record EmailAcceptedResponse(Guid Id, string Status);

public sealed record EmailStatusResponse(
    Guid Id, string Status, string SourceApp, DateTime CreatedAt, DateTime? SentAt, int Attempts,
    IReadOnlyList<string> SentTo, IReadOnlyList<string> InvalidAddresses, IReadOnlyList<string> FailedRecipients,
    EmailLastError? LastError, EmailTestMode TestMode);

public sealed record EmailLastError(string Code, string? Message);

public sealed record EmailTestMode(bool Active);

public sealed record EmailSummary(Guid Id, string Status, string SourceApp, string Subject, DateTime CreatedAt, DateTime? SentAt, JsonElement? Metadata);

public sealed record EmailSearchResponse(IReadOnlyList<EmailSummary> Items, int Page, int PageSize, int Total);
