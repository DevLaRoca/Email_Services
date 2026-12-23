using System.Net;
using Microsoft.AspNetCore.Mvc.Testing;

namespace Mail.Test.Http;

public sealed class DocsSiteTests : IClassFixture<TestApiFactory>, IDisposable
{
    private readonly TestApiFactory baseFactory;
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mail-services-docs-" + Guid.NewGuid().ToString("N"));

    public DocsSiteTests(TestApiFactory factory)
    {
        baseFactory = factory;
        Directory.CreateDirectory(Path.Combine(folder, "servicio-correo"));
        File.WriteAllText(Path.Combine(folder, "index.html"), "<html><body>portada mail-services</body></html>");
        File.WriteAllText(Path.Combine(folder, "servicio-correo", "index.html"), "<html><body>servicio</body></html>");
    }

    public void Dispose()
    {
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    private HttpClient CreateClient(string docsPath) =>
        baseFactory.WithWebHostBuilder(b => b.UseSetting("Docs:Path", docsPath))
            .CreateClient(new WebApplicationFactoryClientOptions { AllowAutoRedirect = false });

    [Fact]
    public async Task Portada_EsAnonimaYDevuelveHtml()
    {
        var client = CreateClient(folder);

        var response = await client.GetAsync("/docs/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("text/html", response.Content.Headers.ContentType?.MediaType);
        Assert.Contains("portada mail-services", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Subcarpeta_DevuelveSuIndex()
    {
        var client = CreateClient(folder);

        var response = await client.GetAsync("/docs/servicio-correo/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task DocsSinBarra_Redirige301()
    {
        var client = CreateClient(folder);

        var response = await client.GetAsync("/docs", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.MovedPermanently, response.StatusCode);
        Assert.Equal("/docs/", response.Headers.Location?.OriginalString);
    }

    [Fact]
    public async Task RutaInexistente_Devuelve404()
    {
        var client = CreateClient(folder);

        var response = await client.GetAsync("/docs/no-existe/", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/docs/../appsettings.json")]
    [InlineData("/docs/%2e%2e/appsettings.json")]
    public async Task PathTraversal_NuncaDevuelve200(string url)
    {
        var client = CreateClient(folder);

        var response = await client.GetAsync(url, TestContext.Current.CancellationToken);

        Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task CarpetaInexistente_ArrancaYDocsDevuelve404()
    {
        var client = CreateClient(Path.Combine(folder, "no-existe"));

        var docs = await client.GetAsync("/docs/", TestContext.Current.CancellationToken);
        var live = await client.GetAsync("/health/live", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.NotFound, docs.StatusCode);
        Assert.Equal(HttpStatusCode.OK, live.StatusCode);
    }
}
