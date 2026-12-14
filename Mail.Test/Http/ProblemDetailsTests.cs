using System.Net;
using System.Net.Http.Json;
using System.Text.Json;

namespace Mail.Test.Http;

public class ProblemDetailsTests
{
    private static TestApiFactory ProductionFactory() => new() { EnvironmentName = "Production" };

    [Fact]
    public async Task ErrorNoControlado_500ProblemJsonSinDetalles()
    {
        using var factory = ProductionFactory();
        factory.Store.ThrowOnLookup = true;
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/v1/whoami");
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.InternalServerError, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var raw = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("secreto-interno-de-prueba", raw, StringComparison.Ordinal);
        var body = JsonSerializer.Deserialize<JsonElement>(raw);
        Assert.Equal("INTERNAL_ERROR", body.GetProperty("code").GetString());
        Assert.False(string.IsNullOrEmpty(body.GetProperty("correlationId").GetString()));
    }

    [Fact]
    public async Task RutaInexistente_404ProblemJson()
    {
        using var factory = ProductionFactory();
        var client = factory.CreateClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/no-existe");
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        Assert.Equal("NOT_FOUND", body.GetProperty("code").GetString());
    }

    [Fact]
    public async Task Scalar_EnProduccion_404()
    {
        using var factory = ProductionFactory();
        var client = factory.CreateClient();
        // Con key: sin ella la política de respaldo responde 401 antes de saber que la ruta no existe.
        using var request = new HttpRequestMessage(HttpMethod.Get, "/scalar");
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task Scalar_EnDevelopment_200YOpenApiConEsquemaApiKey()
    {
        using var factory = new TestApiFactory();
        var client = factory.CreateClient();

        var scalar = await client.GetAsync("/scalar", TestContext.Current.CancellationToken);
        var openApi = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, scalar.StatusCode);
        Assert.Equal(HttpStatusCode.OK, openApi.StatusCode);
        var body = await openApi.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        var scheme = body.GetProperty("components").GetProperty("securitySchemes").GetProperty("ApiKey");
        Assert.Equal("apiKey", scheme.GetProperty("type").GetString());
        Assert.Equal("X-Api-Key", scheme.GetProperty("name").GetString());
    }
}
