using Mail.Api.Observability;
using Mail.Api.Sending;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;

namespace Mail.Test.Observability;

public sealed class SmtpHealthCheckTests
{
    [Fact]
    public async Task DosLlamadasDentroDelCache_UnaSolaPrueba()
    {
        var probe = new FakeSmtpProbe();
        var time = new FakeTime(DateTime.UtcNow);
        var check = NewCheck(probe, "smtp.test", time);

        var first = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(10));
        var second = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Healthy, first.Status);
        Assert.Equal(HealthStatus.Healthy, second.Status);
        Assert.Equal(1, probe.Calls);
    }

    [Fact]
    public async Task PasadoElCache_VuelveAProbar()
    {
        var probe = new FakeSmtpProbe();
        var time = new FakeTime(DateTime.UtcNow);
        var check = NewCheck(probe, "smtp.test", time);

        await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);
        time.Advance(TimeSpan.FromSeconds(31));
        await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(2, probe.Calls);
    }

    [Fact]
    public async Task HostVacio_NoConfigurado_SinConectar()
    {
        var probe = new FakeSmtpProbe();
        var check = NewCheck(probe, "", new FakeTime(DateTime.UtcNow));

        var result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("SMTP no configurado", result.Data["error"]);
        Assert.Equal(0, probe.Calls);
    }

    [Fact]
    public async Task PruebaFallida_UnhealthyConError()
    {
        var probe = new FakeSmtpProbe { Fail = new IOException("Connection refused") };
        var check = NewCheck(probe, "smtp.test", new FakeTime(DateTime.UtcNow));

        var result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Unhealthy, result.Status);
        Assert.Equal("SMTP_CONNECTION: No se pudo conectar con el servidor de correo", result.Data["error"]);
    }

    private static SmtpHealthCheck NewCheck(FakeSmtpProbe probe, string host, TimeProvider time) =>
        new(probe, Options.Create(new SmtpOptions { Host = host }), Options.Create(new HealthOptions()), time,
            Microsoft.Extensions.Logging.Abstractions.NullLogger<SmtpHealthCheck>.Instance);

    private sealed class FakeTime(DateTime now) : TimeProvider
    {
        private DateTime current = now;

        public void Advance(TimeSpan by) => current = current.Add(by);

        public override DateTimeOffset GetUtcNow() => new(current, TimeSpan.Zero);
    }
}
