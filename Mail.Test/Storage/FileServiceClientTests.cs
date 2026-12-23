using System.Net;
using System.Text;
using System.Text.Json;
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
            UploadTimeoutSeconds = timeoutSeconds,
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
        Assert.Equal(FileServiceProbe.Unavailable, await client.ProbeAsync(TestContext.Current.CancellationToken));
        Assert.Empty(handler.Requests);
    }

    [Fact]
    public async Task Probe_HealthAnonimo503_UnavailableSinProbarLaKey()
    {
        var handler = new StubHandler((_, _) => Task.FromResult(new HttpResponseMessage(HttpStatusCode.ServiceUnavailable)));

        Assert.Equal(FileServiceProbe.Unavailable, await NewClient(handler).ProbeAsync(TestContext.Current.CancellationToken));

        var request = Assert.Single(handler.Requests);
        Assert.Equal("http://fs.test:5090/health/ready", request.RequestUri!.ToString());
        Assert.False(request.Headers.Contains("X-Api-Key"));
    }

    [Theory]
    [InlineData(404, "FILE_NOT_FOUND", FileServiceProbe.Healthy)]
    [InlineData(400, "VALIDATION_FAILED", FileServiceProbe.Healthy)]
    [InlineData(403, "FILE_FORBIDDEN", FileServiceProbe.Healthy)]
    [InlineData(401, "AUTH_INVALID", FileServiceProbe.KeyRejected)]
    [InlineData(403, "AUTH_SCOPE_MISSING", FileServiceProbe.ScopeMissing)]
    [InlineData(500, "X", FileServiceProbe.Unavailable)]
    [InlineData(429, "X", FileServiceProbe.Unavailable)]
    public async Task Probe_CompruebaLaKeyConUnArchivoInexistente(int status, string code, FileServiceProbe expected)
    {
        var handler = new StubHandler((request, _) => Task.FromResult(request.RequestUri!.AbsolutePath == "/health/ready"
            ? new HttpResponseMessage(HttpStatusCode.OK)
            : Json((HttpStatusCode)status, $$"""{ "code": "{{code}}" }""")));

        Assert.Equal(expected, await NewClient(handler).ProbeAsync(TestContext.Current.CancellationToken));

        Assert.Equal(2, handler.Requests.Count);
        Assert.Equal("http://fs.test:5090/v1/files/00000000-0000-0000-0000-000000000000/access?app=mail-service", handler.Requests[1].RequestUri!.ToString());
        Assert.Equal(TestApiKey, handler.Requests[1].Headers.GetValues("X-Api-Key").Single());
    }

    [Fact]
    public async Task Probe_ConErrorDeRed_NoLanza()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("caído"));

        Assert.Equal(FileServiceProbe.Unavailable, await NewClient(handler).ProbeAsync(TestContext.Current.CancellationToken));
    }

    private sealed record CapturedPart(string Name, string? FileName, string? ContentType, string Text);

    private static FileUploadRequest NewUpload(string? correlationId = "corr-1") => new(
        "a.pdf", "application/pdf", new byte[] { 1, 2, 3 }, new string('a', 64), "key-1", "tareas-programadas", correlationId);

    private static StubHandler UploadHandler(List<CapturedPart> parts, Func<HttpResponseMessage> response) => new(async (request, ct) =>
    {
        foreach (var part in Assert.IsType<MultipartFormDataContent>(request.Content))
        {
            parts.Add(new CapturedPart(
                part.Headers.ContentDisposition!.Name!.Trim('"'),
                part.Headers.ContentDisposition.FileName,
                part.Headers.ContentType?.MediaType,
                await part.ReadAsStringAsync(ct)));
        }

        return response();
    });

    [Theory]
    [InlineData(201, true)]
    [InlineData(200, false)]
    public async Task Upload_EnviaMultipartConMetadataPrimero_YParseaLaRespuesta(int status, bool created)
    {
        var parts = new List<CapturedPart>();
        var handler = UploadHandler(parts, () => Json((HttpStatusCode)status, $$"""
            { "fileId": "{{FileId}}", "size": 3, "sha256": "{{new string('A', 64)}}", "expiresAt": "2027-01-20T12:00:05Z" }
            """));

        var result = await NewClient(handler).UploadAsync(NewUpload(), TestContext.Current.CancellationToken);

        Assert.Equal(FileId, result.FileId);
        Assert.Equal(3, result.Size);
        Assert.Equal(new string('a', 64), result.Sha256);
        Assert.Equal(created, result.Created);
        Assert.Equal(DateTimeOffset.Parse("2027-01-20T12:00:05Z", System.Globalization.CultureInfo.InvariantCulture), result.ExpiresAt);

        var request = Assert.Single(handler.Requests);
        Assert.Equal(HttpMethod.Post, request.Method);
        Assert.Equal("http://fs.test:5090/v1/files", request.RequestUri!.ToString());
        Assert.Equal(TestApiKey, Assert.Single(request.Headers.GetValues("X-Api-Key")));
        Assert.Equal("key-1", Assert.Single(request.Headers.GetValues("Idempotency-Key")));
        Assert.Equal("corr-1", Assert.Single(request.Headers.GetValues("X-Correlation-Id")));

        Assert.Equal(["metadata", "file"], parts.Select(p => p.Name));
        Assert.Equal("application/json", parts[0].ContentType);
        using var metadata = JsonDocument.Parse(parts[0].Text);
        Assert.Equal(
            ["contentType", "expectedSha256", "fileName", "retention", "tags"],
            metadata.RootElement.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("a.pdf", metadata.RootElement.GetProperty("fileName").GetString());
        Assert.Equal("application/pdf", metadata.RootElement.GetProperty("contentType").GetString());
        Assert.Equal("standard", metadata.RootElement.GetProperty("retention").GetString());
        Assert.Equal(new string('a', 64), metadata.RootElement.GetProperty("expectedSha256").GetString());
        var tags = metadata.RootElement.GetProperty("tags");
        // Solo "source": File Service rechaza claves de tag en camelCase (como "sourceApp").
        Assert.Equal(["source"], tags.EnumerateObject().Select(p => p.Name).ToArray());
        Assert.Equal("mail-service", tags.GetProperty("source").GetString());
        Assert.Equal("a.pdf", parts[1].FileName?.Trim('"'));
        Assert.Equal("application/pdf", parts[1].ContentType);
    }

    [Fact]
    public async Task Upload_SinCorrelationId_NoEnviaElHeader()
    {
        var handler = UploadHandler([], () => Json(HttpStatusCode.Created, $$"""{ "fileId": "{{FileId}}", "size": 3, "sha256": "x" }"""));

        await NewClient(handler).UploadAsync(NewUpload(null), TestContext.Current.CancellationToken);

        Assert.False(handler.Requests[0].Headers.Contains("X-Correlation-Id"));
    }

    [Fact]
    public async Task Upload_400ConErrores_GuardaElDetalleParaElLog()
    {
        var handler = UploadHandler([], () => Json(HttpStatusCode.BadRequest,
            """{ "code": "VALIDATION_FAILED", "errors": { "tags.sourceApp": ["Clave de tag inválida."] } }"""));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).UploadAsync(NewUpload(), TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Rejected, ex.Error);
        Assert.Contains("tags.sourceApp", ex.Detail, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(400, "IDEMPOTENCY_KEY_REQUIRED", FileServiceError.Misconfigured)]
    [InlineData(400, "METADATA_MUST_PRECEDE_FILE", FileServiceError.Misconfigured)]
    [InlineData(400, "RETENTION_INVALID", FileServiceError.Misconfigured)]
    [InlineData(400, "VALIDATION_FAILED", FileServiceError.Rejected)]
    [InlineData(400, "FILE_EMPTY", FileServiceError.Rejected)]
    [InlineData(401, "AUTH_INVALID", FileServiceError.Misconfigured)]
    [InlineData(403, "AUTH_SCOPE_MISSING", FileServiceError.Misconfigured)]
    [InlineData(403, "RETENTION_FORBIDDEN", FileServiceError.Misconfigured)]
    [InlineData(409, "IDEMPOTENCY_IN_PROGRESS", FileServiceError.Unavailable)]
    [InlineData(409, "IDEMPOTENCY_CONFLICT", FileServiceError.Misconfigured)]
    [InlineData(413, "FILE_TOO_LARGE", FileServiceError.TooLarge)]
    [InlineData(415, "FILE_TYPE_NOT_ALLOWED", FileServiceError.Rejected)]
    [InlineData(422, "FILE_INFECTED", FileServiceError.Rejected)]
    [InlineData(422, "FILE_CHECKSUM_MISMATCH", FileServiceError.Unavailable)]
    [InlineData(429, "X", FileServiceError.Unavailable)]
    [InlineData(500, "X", FileServiceError.Unavailable)]
    [InlineData(503, "X", FileServiceError.Unavailable)]
    [InlineData(404, "X", FileServiceError.Misconfigured)]
    [InlineData(302, "X", FileServiceError.Misconfigured)]
    public async Task Upload_HttpDeError_SeMapea(int status, string code, FileServiceError expected)
    {
        var handler = UploadHandler([], () => Json((HttpStatusCode)status, $$"""{ "code": "{{code}}" }"""));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).UploadAsync(NewUpload(), TestContext.Current.CancellationToken));

        Assert.Equal(expected, ex.Error);
        Assert.Equal(status, ex.HttpStatus);
        Assert.Equal(code, ex.Code);
    }

    [Fact]
    public async Task Upload_RespuestaIlegibleOSinFileId_EsUnavailable()
    {
        var handler = UploadHandler([], () => Json(HttpStatusCode.Created, """{ "size": 3 }"""));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).UploadAsync(NewUpload(), TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Fact]
    public async Task Upload_Timeout_EsUnavailable()
    {
        var handler = new StubHandler(async (_, ct) =>
        {
            await Task.Delay(Timeout.Infinite, ct);
            return new HttpResponseMessage(HttpStatusCode.OK);
        });

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler, timeoutSeconds: 1).UploadAsync(NewUpload(), TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Fact]
    public async Task Upload_ErrorDeRed_EsUnavailable()
    {
        var handler = new StubHandler((_, _) => throw new HttpRequestException("sin ruta"));

        var ex = await Assert.ThrowsAsync<FileServiceException>(() => NewClient(handler).UploadAsync(NewUpload(), TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }
}
