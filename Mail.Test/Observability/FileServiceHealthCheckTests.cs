using Mail.Api.Observability;
using Mail.Test.Storage;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Mail.Test.Observability;

public sealed class FileServiceHealthCheckTests
{
    private sealed class ManualTime : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 21, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }

    [Fact]
    public async Task Resultado_SeGuarda30Segundos()
    {
        var client = new FakeFileServiceClient { ProbeResult = false };
        var time = new ManualTime();
        using var check = new FileServiceHealthCheck(client, Options.Create(new HealthOptions()), time, NullLogger<FileServiceHealthCheck>.Instance);
        async Task<HealthStatus> StatusAsync() => (await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken)).Status;

        Assert.Equal(HealthStatus.Degraded, await StatusAsync());
        client.ProbeResult = true;
        time.Now = time.Now.AddSeconds(29);
        Assert.Equal(HealthStatus.Degraded, await StatusAsync());
        Assert.Equal(1, client.ProbeCalls);

        time.Now = time.Now.AddSeconds(1);
        Assert.Equal(HealthStatus.Healthy, await StatusAsync());
        Assert.Equal(2, client.ProbeCalls);
    }
}
