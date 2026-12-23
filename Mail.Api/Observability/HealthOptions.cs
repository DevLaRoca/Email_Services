namespace Mail.Api.Observability;

public sealed class HealthOptions
{
    public int SmtpCacheSeconds { get; set; } = 30;
    public int SmtpTimeoutSeconds { get; set; } = 10;
    public int FileServiceCacheSeconds { get; set; } = 30;
    public int QueueMaxAgeSeconds { get; set; } = 900;
    public int QueueStatsSeconds { get; set; } = 15;
}
