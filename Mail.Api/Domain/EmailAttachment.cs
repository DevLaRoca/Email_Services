namespace Mail.Api.Domain;

public sealed class EmailAttachment
{
    public long EmailAttachmentId { get; set; }
    public Guid EmailId { get; set; }
    public string FileName { get; set; } = null!;
    public string ContentType { get; set; } = null!;
    public long? SizeBytes { get; set; }
    public bool Inline { get; set; }
    public string? ContentId { get; set; }
    public AttachmentStorageKind StorageKind { get; set; }
    public string StorageRef { get; set; } = null!;
    public string? Sha256 { get; set; }
    public DateTime? ExpiresAt { get; set; }
    public DateTime? PurgedAt { get; set; }

    public EmailMessage Email { get; set; } = null!;
}
