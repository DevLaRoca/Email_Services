namespace Mail.Api.Sending;

public interface ISmtpProbe
{
    Task ProbeAsync(CancellationToken ct);
}
