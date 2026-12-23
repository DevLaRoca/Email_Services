namespace Mail.Api.Domain;

public sealed class EmailAttempt
{
    public long EmailAttemptId { get; set; }
    public Guid EmailId { get; set; }
    public DateTime StartedAt { get; set; }
    public int ElapsedMs { get; set; }
    public AttemptResult Result { get; set; }
    public string? ErrorCode { get; set; }
    public string? ErrorMessage { get; set; }
    public string? SmtpStatus { get; set; }

    public EmailMessage Email { get; set; } = null!;
}
