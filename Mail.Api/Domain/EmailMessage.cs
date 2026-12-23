namespace Mail.Api.Domain;

public sealed class EmailMessage
{
    public Guid EmailId { get; set; }
    public string SourceApp { get; set; } = null!;
    public int ApiClientId { get; set; }

    /// <summary>
    /// Única por (SourceApp, IdempotencyKey). En el script SQL es una CONSTRAINT (error 2627 al violarla);
    /// EF la crea como índice único (error 2601). La capa de envío debe capturar ambos números.
    /// </summary>
    public string IdempotencyKey { get; set; } = null!;
    public int? TemplateId { get; set; }
    public string? FromAddress { get; set; }
    public string? FromName { get; set; }
    public string Subject { get; set; } = null!;
    public string? Body { get; set; }
    public EmailLayout Layout { get; set; } = EmailLayout.Corporativo;
    public string? Signature { get; set; }
    public bool Sensitive { get; set; }
    public EmailStatus Status { get; set; } = EmailStatus.Queued;
    public EmailPriority Priority { get; set; } = EmailPriority.Normal;
    public int Attempts { get; set; }
    public DateTime NextAttemptAt { get; set; }
    public DateTime? SendingStartedAt { get; set; }
    public DateTime? SentAt { get; set; }
    public DateTime CreatedAt { get; set; }
    public string? CorrelationId { get; set; }
    public string? LastErrorCode { get; set; }
    public string? LastErrorMessage { get; set; }
    public bool TestModeActive { get; set; }
    public string? Metadata { get; set; }
    public byte[] RowVersion { get; set; } = null!;

    public ApiClient ApiClient { get; set; } = null!;
    public EmailTemplate? Template { get; set; }
    public ICollection<EmailRecipient> Recipients { get; set; } = [];
    public ICollection<EmailAttachment> Attachments { get; set; } = [];
    public ICollection<EmailAttempt> AttemptsLog { get; set; } = [];
}
