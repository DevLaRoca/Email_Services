namespace Mail.Api.Domain;

public sealed class ApiClient
{
    public int ApiClientId { get; set; }
    public string SourceApp { get; set; } = null!;
    public string? Description { get; set; }
    public byte[] KeyHash { get; set; } = null!;
    public bool CanSend { get; set; } = true;
    public bool CanAdmin { get; set; }
    public string? FromAddress { get; set; }
    public string? FromName { get; set; }
    public int? MaxPerMinute { get; set; }
    public bool Active { get; set; } = true;
    public DateTime? ExpiresAt { get; set; }
    public DateTime CreatedAt { get; set; }
}
