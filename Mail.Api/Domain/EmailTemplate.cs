namespace Mail.Api.Domain;

public sealed class EmailTemplate
{
    public int TemplateId { get; set; }
    public string Key { get; set; } = null!;
    public int? LegacyTemplateId { get; set; }
    public string Description { get; set; } = null!;
    public string? Subject { get; set; }
    public string? Html { get; set; }
    public string? DefaultTo { get; set; }
    public string? DefaultCc { get; set; }
    public string? DefaultBcc { get; set; }
    public bool Active { get; set; } = true;
    public DateTime CreatedAt { get; set; }
    public string? CreatedBy { get; set; }
    public DateTime? UpdatedAt { get; set; }
    public string? UpdatedBy { get; set; }
}
