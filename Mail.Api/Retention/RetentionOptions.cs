namespace Mail.Api.Retention;

public sealed class RetentionOptions
{
    public bool Enabled { get; set; } = true;
    public int BodyDays { get; set; } = 30;
    public int RecordDays { get; set; } = 365;
    public int RunAtHour { get; set; } = 2;
    public int BatchSize { get; set; } = 500;
    public int OrphanMinAgeHours { get; set; } = 24;
}
