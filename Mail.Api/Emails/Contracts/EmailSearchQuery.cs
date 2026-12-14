namespace Mail.Api.Emails.Contracts;

public sealed record EmailSearchQuery(string? SourceApp, string? Status, DateTime? From, DateTime? To, int Page = 1, int PageSize = 50);
