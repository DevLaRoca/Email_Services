namespace Mail.Api.Domain;

public sealed class EmailRecipient
{
    public long EmailRecipientId { get; set; }
    public Guid EmailId { get; set; }
    public string Address { get; set; } = null!;
    public RecipientKind Kind { get; set; }
    public RecipientStatus Status { get; set; } = RecipientStatus.Pending;
    public string? SmtpStatus { get; set; }

    public EmailMessage Email { get; set; } = null!;
}
