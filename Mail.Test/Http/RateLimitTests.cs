using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Hosting;

namespace Mail.Test.Http;

public class RateLimitTests
{
    [Fact]
    public async Task SuperarElLimite_429ProblemJson_YHealthLiveNoSeLimita()
    {
        using var baseFactory = new TestApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(b => b.UseSetting("RateLimit:PerIpPerMinute", "3"));
        var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < 3; i++)
        {
            using var ok = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
            ok.Headers.Add("X-Api-Key", TestApiFactory.SendKey);
            Assert.Equal(HttpStatusCode.OK, (await client.SendAsync(ok, ct)).StatusCode);
        }

        using var limited = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
        limited.Headers.Add("X-Api-Key", TestApiFactory.SendKey);
        var response = await client.SendAsync(limited, ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.NotNull(response.Headers.RetryAfter);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(ct);
        Assert.Equal("RATE_LIMITED", body.GetProperty("code").GetString());

        var health = await client.GetAsync("/health/live", ct);
        Assert.Equal(HttpStatusCode.OK, health.StatusCode);
    }

    [Fact]
    public async Task KeysInvalidas_TambienCuentan_BarridoFrenadoCon429()
    {
        using var baseFactory = new TestApiFactory();
        using var factory = baseFactory.WithWebHostBuilder(b => b.UseSetting("RateLimit:PerIpPerMinute", "3"));
        var client = factory.CreateClient();
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < 3; i++)
        {
            using var bad = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
            bad.Headers.Add("X-Api-Key", $"key-inventada-{i}");
            Assert.Equal(HttpStatusCode.Unauthorized, (await client.SendAsync(bad, ct)).StatusCode);
        }

        using var next = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
        next.Headers.Add("X-Api-Key", "key-inventada-3");
        var response = await client.SendAsync(next, ct);

        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
    }
}
