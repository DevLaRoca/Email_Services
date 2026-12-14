using System.Text.RegularExpressions;

namespace Mail.Test.Http;

public partial class CorrelationIdTests(TestApiFactory factory) : IClassFixture<TestApiFactory>
{
    [GeneratedRegex("^[0-9a-f]{32}$")]
    private static partial Regex Hex32();

    [Fact]
    public async Task SinHeader_GeneraUnoDe32Hex()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Matches(Hex32(), response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Fact]
    public async Task ConHeaderValido_DevuelveElMismo()
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.Add("X-Correlation-Id", "job-123:abc_1.2");

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal("job-123:abc_1.2", response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Theory]
    [InlineData("con espacios")]
    [InlineData("aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa")]
    public async Task ConHeaderInvalido_GeneraUnoNuevo(string value)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/health/live");
        request.Headers.TryAddWithoutValidation("X-Correlation-Id", value);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Matches(Hex32(), response.Headers.GetValues("X-Correlation-Id").Single());
    }
}
