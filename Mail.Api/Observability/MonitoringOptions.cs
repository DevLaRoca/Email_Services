namespace Mail.Api.Observability;

public sealed class MonitoringOptions
{
    public IList<string> AllowedNetworks { get; } = new List<string>();
}
