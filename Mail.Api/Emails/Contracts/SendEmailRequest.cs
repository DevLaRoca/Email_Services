using System.Text.Json;

namespace Mail.Api.Emails.Contracts;

public sealed record SendEmailRequest(
    IReadOnlyList<string>? To, IReadOnlyList<string>? Cc, IReadOnlyList<string>? Bcc,
    string? Subject, EmailBodyRequest? Body, EmailTemplateRequest? Template,
    IReadOnlyList<EmailAttachmentRequest>? Attachments,
    string? Priority,
    string? Layout,
    string? Signature, bool Sensitive,
    Dictionary<string, JsonElement>? Metadata);

public sealed record EmailBodyRequest(string? Html);

public sealed record EmailTemplateRequest(string? Key, int? LegacyId, Dictionary<string, string?>? Data);

public sealed record EmailAttachmentRequest(
    string? FileName, string? ContentType, string? ContentBase64,
    string? RenderId, bool Inline, string? ContentId);
