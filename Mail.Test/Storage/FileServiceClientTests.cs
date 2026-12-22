using System.Net;
using System.Text;
using Mail.Api.Emails;
using Mail.Api.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Mail.Test.Storage;

public sealed class FileServiceClientTests
{
    private static readonly Guid FileId = Guid.NewGuid();
    // Valor generado en cada corrida: no es una key real y así no parece un secreto escrito en el código.
    private static readonly string TestApiKey = Guid.NewGuid().ToString("N");

    private sealed class StubHandler(Func<HttpRequestMessage, CancellationToken, Task<HttpResponseMessage>> respond) : HttpMessageHandler
    {
        public List<HttpRequestMessage> Requests { get; } = [];

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Requests.Add(request);
            return respond(request, cancellationToken);
        }
    }

    private static HttpResponseMessage Json(HttpStatusCode status, string json) =>
        new(status) { Content = new StringContent(json, Encoding.UTF8, "application/json") };

    private static FileServiceClient NewClient(StubHandler handler, string baseUrl = "http://fs.test:5090", int timeoutSeconds = 10) =>
        new(new HttpClient(handler), Options.Create(new FileServiceOptions
        {
            BaseUrl = baseUrl,
            ApiKey = TestApiKey,
            AccessTimeoutSeconds = timeoutSeconds,
            DownloadTimeoutSeconds = timeoutSeconds,
        }), NullLogger<FileServiceClient>.Instance);

    [Fact]
    public async Task Access200_ParseaTodo_YEnviaHeaders()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, $$"""
            { "fileId": "{{FileId}}", "allowed": true, "status": "available", "fileName": "a.pdf", "contentType": "application/pdf",
              "size": 10, "sha256": "{{new string('A', 64)}}", "expiresAt": "2027-01-20T12:00:05Z",
              "caller": { "app": "mail-service", "expiresAt": "2026-12-28T12:00:00Z" } }
            """)));
        var client = NewClient(handler);

        var info = await client.CheckAccessAsync(FileId, "tareas-programadas", "corr-1", TestContext.Current.CancellationToken);

        Assert.True(info.Allowed);
        Assert.Equal("available", info.Status);
        Assert.Equal(10, info.Size);
        Assert.Equal(new string('a', 64), info.Sha256);
        Assert.Equal(DateTimeOffset.Parse("2027-01-20T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture), info.ExpiresAt);
        Assert.Equal(DateTimeOffset.Parse("2026-12-28T12:00:00Z", System.Globalization.CultureInfo.InvariantCulture), info.CallerExpiresAt);
        var request = Assert.Single(handler.Requests);
        Assert.Equal($"http://fs.test:5090/v1/files/{FileId:D}/access?app=tareas-programadas", request.RequestUri!.ToString());
        Assert.Equal(TestApiKey, Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Assert.Equal("corr-1", Assert.Single(request.Headers.GetValues("X-Correlation-Id")));
    }

    [Fact]
    public async Task SinCorrelationId_NoEnviaElHeader()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json(HttpStatusCode.OK, """{ "allowed": true, "status": "available" }""")));

        await NewClient(handler).CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken);

        Assert.False(handler.Requests[0].Headers.Contains("X-Correlation-Id"));
    }

    [Theory]
    [InlineData(404, "FILE_NOT_FOUND", FileServiceError.NotFound)]
    [InlineData(410, "FILE_EXPIRED", FileServiceError.Expired)]
    [InlineData(403, "FILE_FORBIDDEN", FileServiceError.Forbidden)]
    [InlineData(403, "AUTH_SCOPE_MISSING", FileServiceError.Misconfigured)]
    [InlineData(401, "AUTH_INVALID", FileServiceError.Misconfigured)]
    [InlineData(400, "VALIDATION_FAILED", FileServiceError.InvalidRequest)]
    [InlineData(500, "X", FileServiceError.Unavailable)]
    [InlineData(503, "X", FileServiceError.Unavailable)]
    [InlineData(429, "X", FileServiceError.Unavailable)]
    [InlineData(409, "X", FileServiceError.Misconfigured)]
    [InlineData(422, "X", FileServiceError.Misconfigured)]
    [InlineData(302, "X", FileServiceError.Misconfigured)]
    public async Task HttpDeError_SeMapea(int status, string code, FileServiceError expected)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(Json((HttpStatusCode)status, $$"""{ "code": "{{code}}" }""")));
        var client = NewClient(handler);

        var access = await Assert.ThrowsAsync<FileServiceException>(() => client.CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken));
        var open = await Assert.ThrowsAsync<FileServiceException>(() => client.OpenReadAsync(FileId, null, TestContext.Current.CancellationToken));

        Assert.Equal(expected, access.Error);
        Assert.Equal(expected, open.Error);
        Assert.Equal(status, access.HttpStatus);
        Assert.Equal(code, access.Code);
    }

    [Fact]
    public async Task ErrorSinCuerpoJson_SeMapeaPorStatus()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound)));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).OpenReadAsync(FileId, null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.NotFound, ex.Error);
        Assert.Null(ex.Code);
    }

    [Fact]
    public async Task Descarga200_DevuelveElStream()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent([1, 2, 3]) }));

        await using var stream = await NewClient(handler).OpenReadAsync(FileId, "c", TestContext.Current.CancellationToken);

        using var copy = new MemoryStream();
        await stream.CopyToAsync(copy, TestContext.Current.CancellationToken);
        Assert.Equal(new byte[] { 1, 2, 3 }, copy.ToArray());
        Assert.Equal($"http://fs.test:5090/v1/files/{FileId:D}", handler.Requests[0].RequestUri!.ToString());
        Assert.Equal(TestApiKey, Assert.Single(handler.Requests[0].Headers.GetValues("X-Api-Key")));
    }

    [Fact]
    public async Task ErrorDeRed_EsUnavailable()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("sin ruta"));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Fact]
    public async Task TimeoutPropio_EsUnavailable()
    {
        var handler = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler, timeoutSeconds: 1).CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Theory]
    [InlineData(200, null)]
    [InlineData(404, 404)]
    public async Task CuerpoDetenidoTrasLosHeaders_NoQuedaColgado(int status, int? mappedStatus)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status) { Content = new StreamContent(new StalledStream()) }));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler, timeoutSeconds: 1)
            .CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken));

        // 200 sin cuerpo: no se sabe nada del archivo. Error sin cuerpo: basta el status.
        Assert.Equal(mappedStatus is null ? FileServiceError.Unavailable : FileServiceError.NotFound, ex.Error);
    }

    [Fact]
    public void ClienteRegistrado_NoSigueRedirects()
    {
        var services = new ServiceCollection();
        services.AddMailEmails(new ConfigurationBuilder().Build());
        using var provider = services.BuildServiceProvider();

        var handler = provider.GetRequiredService<IHttpMessageHandlerFactory>().CreateHandler(nameof(IFileServiceClient));
        while (handler is DelegatingHandler { InnerHandler: { } inner })
        {
            handler = inner;
        }

        Assert.False(Assert.IsType<SocketsHttpHandler>(handler).AllowAutoRedirect);
    }

    private sealed class StalledStream : MemoryStream
    {
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }

        public override async Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.Infinite, cancellationToken);
            return 0;
        }
    }

    [Fact]
    public async Task CancelacionDelLlamador_NoSeEnvuelve()
    {
        using var cts = new CancellationTokenSource();
        var handler = new StubHandler(async (_, ct) =>
        {
            await cts.CancelAsync();
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NewClient(handler).CheckAccessAsync(FileId, "tareas-programadas", null, cts.Token));
    }

    [Fact]
    public async Task BaseUrlVacia_Misconfigured_YProbeEsFalse()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)));
        var client = NewClient(handler, baseUrl: "");

        var access = await Assert.ThrowsAsync<FileServiceException>(() => client.CheckAccessAsync(FileId, "tareas-programadas", null, TestContext.Current.CancellationToken));
        var open = await Assert.ThrowsAsync<FileServiceException>(() => client.OpenReadAsync(FileId, null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Misconfigured, access.Error);
        Assert.Equal(FileServiceError.Misconfigured, open.Error);
        Assert.False(await client.ProbeAsync(TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Theory]
    [InlineData(200, true)]
    [InlineData(503, false)]
    public async Task Probe_EsAnonimo_YSigueElStatus(int status, bool expected)
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage((HttpStatusCode)status)));

        Assert.Equal(expected, await NewClient(handler).ProbeAsync(TestContext.Current.CancellationToken));

        Assert.Equal("http://fs.test:5090/health/ready", handler.Requests[0].RequestUri!.ToString());
        Assert.False(handler.Requests[0].Headers.Contains("X-Api-Key"));
    }

    [Fact]
    public async Task Probe_ConErrorDeRed_NoLanza()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("caído"));

        Assert.False(await NewClient(handler).ProbeAsync(TestContext.Current.CancellationToken));
    }
}
