using Mail.Api.Observability;
using Mail.Api.Storage;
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
        var client = new FakeFileServiceClient { ProbeResult = FileServiceProbe.Unavailable };
        var time = new ManualTime();
        using var check = new FileServiceHealthCheck(client, Options.Create(new HealthOptions()), time, NullLogger<FileServiceHealthCheck>.Instance);
        async Task<HealthStatus> StatusAsync() => (await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken)).Status;

        Assert.Equal(HealthStatus.Degraded, await StatusAsync());
        client.ProbeResult = FileServiceProbe.Healthy;
        time.Now = time.Now.AddSeconds(29);
        Assert.Equal(HealthStatus.Degraded, await StatusAsync());
        Assert.Equal(1, client.ProbeCalls);

        time.Now = time.Now.AddSeconds(1);
        Assert.Equal(HealthStatus.Healthy, await StatusAsync());
        Assert.Equal(2, client.ProbeCalls);
    }

    [Theory]
    [InlineData(FileServiceProbe.KeyRejected, "FILESERVICE_AUTH")]
    [InlineData(FileServiceProbe.ScopeMissing, "FILESERVICE_SCOPE")]
    [InlineData(FileServiceProbe.Unavailable, "File Service no disponible")]
    public async Task KeyOFileServiceMal_DegradedConElMotivo(FileServiceProbe probe, string error)
    {
        var client = new FakeFileServiceClient { ProbeResult = probe };
        using var check = new FileServiceHealthCheck(client, Options.Create(new HealthOptions()), TimeProvider.System, NullLogger<FileServiceHealthCheck>.Instance);

        var result = await check.CheckHealthAsync(new HealthCheckContext(), TestContext.Current.CancellationToken);

        Assert.Equal(HealthStatus.Degraded, result.Status);
        Assert.StartsWith(error, (string)result.Data["error"], StringComparison.Ordinal);
    }
}
