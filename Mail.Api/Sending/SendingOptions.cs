namespace Mail.Api.Sending;

public sealed class SmtpOptions
{
    public string Host { get; set; } = "";
    public int Port { get; set; } = 587;
    public string User { get; set; } = "";
    public string Password { get; set; } = "";
    public string Security { get; set; } = "Auto";
    public int TimeoutMs { get; set; } = 30000;
    public string FromAddress { get; set; } = "";
    public string FromName { get; set; } = "";
}

public sealed class SendingOptions
{
    public bool Enabled { get; set; } = true;
    public int BatchSize { get; set; } = 20;
    /// Límite global de envíos por minuto entre todas las instancias, contado en SQL al reclamar el lote; ≤ 0 = sin límite.
    public int MaxPerMinute { get; set; } = 120;
    public int PollIntervalSeconds { get; set; } = 5;
    public int OrphanMinutes { get; set; } = 10;
}

public sealed class TestModeOptions
{
    public string RedirectTo { get; set; } = "";
    public int MaxRecipients { get; set; } = 3;
}
