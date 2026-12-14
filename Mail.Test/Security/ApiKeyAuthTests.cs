using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mail.Test.Security;

public class ApiKeyAuthTests(TestApiFactory factory) : IClassFixture<TestApiFactory>
{
    private Task<HttpResponseMessage> GetWhoAmI(string? key)
    {
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
        if (key is not null)
        {
            request.Headers.Add("X-Api-Key", key);
        }

        return client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    private static async Task<JsonElement> ReadJson(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    [Fact]
    public async Task SinKey_401ProblemJson()
    {
        var response = await GetWhoAmI(null);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await ReadJson(response);
        Assert.Equal("AUTH_INVALID_KEY", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task KeyInexistente_401()
    {
        var response = await GetWhoAmI("no-existe");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal("AUTH_INVALID_KEY", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task KeyValida_200ConSourceApp()
    {
        var response = await GetWhoAmI(TestApiFactory.SendKey);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal("tareas-programadas", body.GetProperty("sourceApp").GetString());
    }

    [Fact]
    public async Task DosKeysDelMismoSourceApp_AmbasFuncionan()
    {
        var first = await GetWhoAmI(TestApiFactory.SendKey);
        var second = await GetWhoAmI(TestApiFactory.SendKeyRotated);

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
    }

    [Fact]
    public async Task KeySinPermisoSend_403()
    {
        var response = await GetWhoAmI(TestApiFactory.NoSendKey);

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
        var body = await ReadJson(response);
        Assert.Equal("AUTH_FORBIDDEN", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task HealthLive_SinKey_200()
    {
        var client = factory.CreateClient();

        var response = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
