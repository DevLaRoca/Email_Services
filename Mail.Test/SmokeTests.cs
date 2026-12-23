using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Mail.Test;

public class SmokeTests(TestApiFactory factory)
    : IClassFixture<TestApiFactory>
{
    [Fact]
    public async Task HealthLive_Returns200()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public void LimiteDelCuerpo_EsElMismoEnKestrelYEnIis()
    {
        // MaxAttachmentMB = 15 → 15 x 1.4 MB + 2 MB.
        const long Expected = (long)(15 * 1.4 * 1024 * 1024) + (2 * 1024 * 1024);

        var kestrel = factory.Services.GetRequiredService<IOptions<KestrelServerOptions>>().Value;
        var iis = factory.Services.GetRequiredService<IOptions<IISServerOptions>>().Value;

        Assert.Equal(Expected, kestrel.Limits.MaxRequestBodySize);
        Assert.Equal(Expected, iis.MaxRequestBodySize);
    }
}
