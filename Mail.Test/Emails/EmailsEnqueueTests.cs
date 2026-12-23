using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mail.Api.Domain;
using Mail.Api.Security;
using Mail.Api.Storage;
using Mail.Test.Db;
using Microsoft.EntityFrameworkCore;

namespace Mail.Test.Emails;

internal static class EmailApi
{
    public static readonly string[] ToA = ["a@x.com"];
    public static readonly string[] ToMixed = ["ok@x.com", "malo"];
    public static readonly string[] ToInvalid = ["malo"];

    public static async Task<HttpResponseMessage> PostAsync(HttpClient client, string apiKey, string? idempotencyKey, object body)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/emails") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Api-Key", apiKey);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<HttpResponseMessage> SendAsync(HttpClient client, string apiKey, HttpMethod method, string url)
    {
        using var request = new HttpRequestMessage(method, url);
        request.Headers.Add("X-Api-Key", apiKey);
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    public static async Task<JsonElement> JsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);

    public static async Task<Guid> CreateAsync(HttpClient client, string apiKey, object body)
    {
        var response = await PostAsync(client, apiKey, Guid.NewGuid().ToString(), body);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        return (await JsonAsync(response)).GetProperty("id").GetGuid();
    }
}

[Collection("db")]
public class EmailsEnqueueTests(LocalDbFixture db)
{
    private const string Skip = "LocalDB no disponible";

    [Fact]
    public async Task JsonNuevo_202_YRepetido_200ConElMismoId()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var body = new { to = EmailApi.ToA, subject = "Hola", body = new { html = "<p>x</p>" } };

        var first = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);
        var second = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        var created = await EmailApi.JsonAsync(first);
        var id = created.GetProperty("id").GetGuid();
        Assert.Equal("Queued", created.GetProperty("status").GetString());
        Assert.Equal($"/v1/emails/{id}", first.Headers.Location?.OriginalString);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Equal(id, (await EmailApi.JsonAsync(second)).GetProperty("id").GetGuid());

        var (status, recipients) = await factory.WithDbAsync(async ctx =>
        {
            var message = await ctx.EmailMessages.AsNoTracking().SingleAsync(e => e.EmailId == id, TestContext.Current.CancellationToken);
            var list = await ctx.EmailRecipients.AsNoTracking().Where(r => r.EmailId == id).ToListAsync(TestContext.Current.CancellationToken);
            return (message.Status, list);
        });
        Assert.Equal(EmailStatus.Queued, status);
        Assert.Single(recipients);
        Assert.Equal(RecipientStatus.Pending, recipients[0].Status);
    }

    [Fact]
    public async Task CincoConcurrentes_MismaKey_UnSoloRegistro()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var body = new { to = EmailApi.ToA, subject = "Hola", body = new { html = "<p>x</p>" } };

        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body)));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Accepted));
        Assert.Equal(4, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        var count = await factory.WithDbAsync(ctx => ctx.EmailMessages.CountAsync(e => e.IdempotencyKey == key, TestContext.Current.CancellationToken));
        Assert.Equal(1, count);
    }

    [Fact]
    public async Task MismaKeyDeOtraSourceApp_CreaOtroCorreo()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var body = new { to = EmailApi.ToA, subject = "Hola", body = new { html = "<p>x</p>" } };

        var first = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);
        var second = await EmailApi.PostAsync(client, DbApiFactory.KeyPortal, key, body);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, second.StatusCode);
    }

    [Fact]
    public async Task PlantillaPorKeyConBody_SumaCcRenderizaAsuntoYUsaCuerpoDelPedido()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            body = new { html = "<p>propio</p>" },
            template = new { key = "estado-cuenta", data = new Dictionary<string, string> { ["MES"] = "Noviembre" } },
        });

        var (message, recipients) = await factory.WithDbAsync(async ctx =>
        {
            var m = await ctx.EmailMessages.AsNoTracking().SingleAsync(e => e.EmailId == id, TestContext.Current.CancellationToken);
            var r = await ctx.EmailRecipients.AsNoTracking().Where(x => x.EmailId == id).ToListAsync(TestContext.Current.CancellationToken);
            return (m, r);
        });
        Assert.Equal("Estado Noviembre", message.Subject);
        Assert.Equal("<p>propio</p>", message.Body);
        Assert.Contains(recipients, r => r.Address == "copia@dominio.com" && r.Kind == RecipientKind.Cc);
    }

    [Fact]
    public async Task PlantillaPorLegacyIdSinBody_RenderizaCuerpoCodificado()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            template = new { legacyId = 12, data = new Dictionary<string, string> { ["MES"] = "Noviembre", ["NOMBRE"] = "<b>Ana</b>" } },
        });

        var body = await factory.WithDbAsync(ctx => ctx.EmailMessages.AsNoTracking().Where(e => e.EmailId == id).Select(e => e.Body).SingleAsync(TestContext.Current.CancellationToken));
        Assert.Equal("<p>Hola &lt;b&gt;Ana&lt;/b&gt;</p>", body);
    }

    [Fact]
    public async Task PlantillaSinDatoNombre_400TemplateDataMissing()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            template = new { legacyId = 12, data = new Dictionary<string, string> { ["MES"] = "Noviembre" } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var problem = await EmailApi.JsonAsync(response);
        Assert.Equal("TEMPLATE_DATA_MISSING", problem.GetProperty("code").GetString());
        Assert.Equal("NOMBRE", problem.GetProperty("missingKeys")[0].GetString());
    }

    [Theory]
    [InlineData("no-existe")]
    [InlineData("inactiva")]
    public async Task PlantillaInexistenteOInactiva_400TemplateNotFound(string templateKey)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            template = new { key = templateKey },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("TEMPLATE_NOT_FOUND", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task DireccionesMixtas_202YGetMuestraInvalidAddresses()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToMixed,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
        });

        var get = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Get, $"/v1/emails/{id}");
        var json = await EmailApi.JsonAsync(get);
        Assert.Equal("malo", json.GetProperty("invalidAddresses")[0].GetString());
    }

    [Fact]
    public async Task TodasInvalidas_400NoValidRecipients_YSinDestinatarios_400NoRecipients()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var invalid = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(),
            new { to = EmailApi.ToInvalid, subject = "Hola", body = new { html = "<p>x</p>" } });
        var none = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(),
            new { subject = "Hola", body = new { html = "<p>x</p>" } });

        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Equal("EMAIL_NO_VALID_RECIPIENTS", (await EmailApi.JsonAsync(invalid)).GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, none.StatusCode);
        Assert.Equal("EMAIL_NO_RECIPIENTS", (await EmailApi.JsonAsync(none)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task SinIdempotencyKey_400()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, null,
            new { to = EmailApi.ToA, subject = "Hola", body = new { html = "<p>x</p>" } });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("IDEMPOTENCY_KEY_REQUIRED", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task AdjuntoQueSuperaElMaximo_400TooLarge()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["Limits:MaxAttachmentMB"] = "1" });
        var client = factory.CreateClient();
        var big = Convert.ToBase64String(new byte[(1024 * 1024) + 10]);

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
            attachments = new[] { new { fileName = "grande.bin", contentBase64 = big } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_TOO_LARGE", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
        Assert.Empty(factory.FileService.Uploads);
    }

    [Theory]
    [InlineData("Hola\r\nBcc: x@evil.com")]
    [InlineData("Hola\nX-Header: 1")]
    public async Task AsuntoConSaltoDeLinea_400ValidationFailed(string subject)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            subject,
            body = new { html = "<p>x</p>" },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("VALIDATION_FAILED", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Base64Invalido_400AttachmentInvalid()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
            attachments = new[] { new { fileName = "a.txt", contentBase64 = "###" } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_INVALID", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    private static object FileBody(params object[] attachments) => new
    {
        to = EmailApi.ToA,
        subject = "Hola",
        body = new { html = "<p>x</p>" },
        attachments,
    };

    private static async Task<(HttpResponseMessage Response, string? Code)> PostWithCodeAsync(HttpClient client, object body, string apiKey = TestApiFactory.SendKey)
    {
        var response = await EmailApi.PostAsync(client, apiKey, Guid.NewGuid().ToString(), body);
        var code = response.Content.Headers.ContentLength is 0 ? null : (await EmailApi.JsonAsync(response)).GetProperty("code").GetString();
        return (response, code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FileIdYBase64JuntosOSinNinguno_400AttachmentInvalid(bool both)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        object attachment = both
            ? new { fileId = Guid.NewGuid(), fileName = "a.txt", contentBase64 = "QQ==" }
            : new { fileName = "a.txt" };

        var (response, code) = await PostWithCodeAsync(client, FileBody(attachment));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_INVALID", code);
        Assert.Empty(factory.FileService.AccessCalls);
    }

    [Fact]
    public async Task Base64SinFileName_400AttachmentInvalid()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var (response, code) = await PostWithCodeAsync(client, FileBody(new { contentBase64 = "QQ==" }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_INVALID", code);
    }

    [Fact]
    public async Task Multipart_415()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent("{}", Encoding.UTF8, "application/json"), "email");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/emails") { Content = form };
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.UnsupportedMediaType, response.StatusCode);
    }

    [Fact]
    public async Task SourceAppFueraDelPatronConFileId_400Forbidden_SinLlamarAFileService()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        factory.Store.Add("key-app-mala", new ApiClientIdentity(9, "App_Mala", true, false));
        var client = factory.CreateClient();
        var id = factory.FileService.AddFile([1, 2, 3]);

        var (response, code) = await PostWithCodeAsync(client, FileBody(new { fileId = id }), "key-app-mala");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ATTACHMENT_FORBIDDEN", code);
        Assert.Empty(factory.FileService.AccessCalls);
    }

    [Theory]
    [InlineData("denied", 400, "ATTACHMENT_FORBIDDEN")]
    [InlineData("expired", 400, "ATTACHMENT_EXPIRED")]
    [InlineData("deleted", 400, "ATTACHMENT_EXPIRED")]
    [InlineData("pending", 400, "ATTACHMENT_NOT_FOUND")]
    [InlineData("own-soon", 400, "EMAIL_ATTACHMENT_EXPIRES_TOO_SOON")]
    [InlineData("caller-soon", 400, "EMAIL_ATTACHMENT_EXPIRES_TOO_SOON")]
    [InlineData("ex-notfound", 400, "ATTACHMENT_NOT_FOUND")]
    [InlineData("ex-forbidden", 400, "ATTACHMENT_FORBIDDEN")]
    [InlineData("ex-invalid", 400, "ATTACHMENT_FORBIDDEN")]
    [InlineData("ex-expired", 400, "ATTACHMENT_EXPIRED")]
    [InlineData("ex-misconfigured", 503, "FILE_SERVICE_UNAVAILABLE")]
    [InlineData("ex-unavailable", 503, "FILE_SERVICE_UNAVAILABLE")]
    [InlineData("no-sha", 503, "FILE_SERVICE_UNAVAILABLE")]
    public async Task ResultadoDeAccess_SeTraduceALaRespuesta(string scenario, int status, string expectedCode)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var fake = factory.FileService;
        var id = fake.AddFile([1, 2, 3]);
        var ok = fake.Access[id];
        switch (scenario)
        {
            case "denied": fake.Access[id] = ok with { Allowed = false }; break;
            case "expired": fake.Access[id] = ok with { Status = "expired" }; break;
            case "deleted": fake.Access[id] = ok with { Status = "deleted" }; break;
            case "pending": fake.Access[id] = ok with { Status = "pending" }; break;
            case "own-soon": fake.Access[id] = ok with { ExpiresAt = DateTimeOffset.UtcNow.AddHours(1) }; break;
            case "caller-soon": fake.Access[id] = ok with { CallerExpiresAt = DateTimeOffset.UtcNow.AddHours(1) }; break;
            case "no-sha": fake.Access[id] = ok with { Sha256 = null }; break;
            case "ex-notfound": fake.AccessErrors[id] = new FileServiceException(FileServiceError.NotFound, 404, null, "x"); break;
            case "ex-forbidden": fake.AccessErrors[id] = new FileServiceException(FileServiceError.Forbidden, 403, null, "x"); break;
            case "ex-invalid": fake.AccessErrors[id] = new FileServiceException(FileServiceError.InvalidRequest, 400, null, "x"); break;
            case "ex-expired": fake.AccessErrors[id] = new FileServiceException(FileServiceError.Expired, 410, null, "x"); break;
            case "ex-misconfigured": fake.AccessErrors[id] = new FileServiceException(FileServiceError.Misconfigured, 401, null, "x"); break;
            default: fake.AccessErrors[id] = new FileServiceException(FileServiceError.Unavailable, 503, null, "x"); break;
        }

        var (response, code) = await PostWithCodeAsync(client, FileBody(new { fileId = id }));

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(expectedCode, code);
        if (status == 503)
        {
            Assert.Equal(TimeSpan.FromSeconds(30), response.Headers.RetryAfter?.Delta);
        }

        Assert.Equal(0, await factory.WithDbAsync(ctx => ctx.EmailAttachments.CountAsync(a => a.StorageRef == id.ToString("D"), TestContext.Current.CancellationToken)));
    }

    [Fact]
    public async Task FileIdMasGrandeQueElMaximo_400TooLarge()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["Limits:MaxAttachmentMB"] = "1" });
        var client = factory.CreateClient();
        var id = factory.FileService.AddFile([1, 2, 3]);
        factory.FileService.Access[id] = factory.FileService.Access[id] with { Size = 2 * 1024 * 1024 };

        var (response, code) = await PostWithCodeAsync(client, FileBody(new { fileId = id }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_TOO_LARGE", code);
    }

    [Fact]
    public async Task FileIdValido_GuardaShaYExpiraElMenor_YLlamaUnaVezPorFileId()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var content = Encoding.UTF8.GetBytes("pdf-falso");
        var own = DateTimeOffset.UtcNow.AddDays(30);
        var caller = DateTimeOffset.UtcNow.AddDays(10);
        var id = factory.FileService.AddFile(content, "doc.pdf", "application/pdf", own, caller);

        var emailId = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, FileBody(
            new { fileId = id },
            new { fileId = id, fileName = "otro.pdf", contentType = "application/x-otro" }));

        Assert.Single(factory.FileService.AccessCalls);
        var rows = await factory.WithDbAsync(ctx => ctx.EmailAttachments.AsNoTracking().Where(a => a.EmailId == emailId).OrderBy(a => a.EmailAttachmentId).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(2, rows.Count);
        Assert.All(rows, row =>
        {
            Assert.Equal(AttachmentStorageKind.FileService, row.StorageKind);
            Assert.Equal(id.ToString("D"), row.StorageRef);
            Assert.Equal(content.Length, row.SizeBytes);
            Assert.Equal(Mail.Test.Storage.FakeFileServiceClient.Sha256Of(content), row.Sha256);
            Assert.Equal(caller.UtcDateTime, row.ExpiresAt!.Value, TimeSpan.FromMilliseconds(5));
        });
        Assert.Equal(("doc.pdf", "application/pdf"), (rows[0].FileName, rows[0].ContentType));
        Assert.Equal(("otro.pdf", "application/x-otro"), (rows[1].FileName, rows[1].ContentType));
    }

    private static object Base64Body(params object[] attachments) => FileBody(attachments);

    private static object Base64(string fileName, byte[] content, string? contentType = null) => contentType is null
        ? new { fileName, contentBase64 = Convert.ToBase64String(content) }
        : new { fileName, contentBase64 = Convert.ToBase64String(content), contentType };

    [Fact]
    public async Task Base64_SeSubeAFileService_YQuedaFilaFileService()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var content = Encoding.UTF8.GetBytes("hola");

        var emailId = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Base64Body(Base64("a.txt", content, "text/plain")));

        var upload = Assert.Single(factory.FileService.Uploads);
        Assert.Equal("tareas-programadas", upload.SourceApp);
        Assert.Equal(content, upload.Content.ToArray());
        Assert.Equal(1, factory.FileService.UploadedFiles);
        var row = await factory.WithDbAsync(ctx => ctx.EmailAttachments.AsNoTracking().SingleAsync(a => a.EmailId == emailId, TestContext.Current.CancellationToken));
        Assert.Equal(AttachmentStorageKind.FileService, row.StorageKind);
        Assert.True(Guid.TryParse(row.StorageRef, out var fileId));
        Assert.True(factory.FileService.Content.ContainsKey(fileId));
        Assert.Equal(Mail.Test.Storage.FakeFileServiceClient.Sha256Of(content), row.Sha256);
        Assert.Equal(content.Length, row.SizeBytes);
        Assert.NotNull(row.ExpiresAt);
        Assert.Empty(factory.FileService.AccessCalls);
    }

    [Fact]
    public async Task Base64_MismoPostRepetido_NoSubeOtraVez()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var body = Base64Body(Base64("a.txt", [1, 2, 3]));

        var first = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);
        var second = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);

        Assert.Equal(HttpStatusCode.Accepted, first.StatusCode);
        Assert.Equal(HttpStatusCode.OK, second.StatusCode);
        Assert.Single(factory.FileService.Uploads);
        Assert.Equal(1, factory.FileService.UploadedFiles);
    }

    [Fact]
    public async Task Base64_SegundaSubidaFalla_ElReintentoReutilizaLaKeyDeLaPrimera()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var key = Guid.NewGuid().ToString();
        var body = Base64Body(Base64("a.txt", [1, 2, 3]), Base64("b.txt", [4, 5, 6]));
        factory.FileService.UploadErrors["b.txt"] = new FileServiceException(FileServiceError.Unavailable, 503, null, "caído");

        var failed = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);
        factory.FileService.UploadErrors.Clear();
        var retried = await EmailApi.PostAsync(client, TestApiFactory.SendKey, key, body);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, failed.StatusCode);
        Assert.Equal(HttpStatusCode.Accepted, retried.StatusCode);
        var uploads = factory.FileService.Uploads.ToList();
        // 1.ª vuelta: a (ok) y b (falla); reintento: a y b otra vez, con las mismas keys.
        Assert.Equal(4, uploads.Count);
        Assert.Equal(uploads[0].IdempotencyKey, uploads[2].IdempotencyKey);
        Assert.Equal(uploads[1].IdempotencyKey, uploads[3].IdempotencyKey);
        Assert.Equal(2, factory.FileService.UploadedFiles);
    }

    [Fact]
    public async Task Base64_ArchivoSobreMaxUploadMB_400TooLarge_SinSubir()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["FileService:MaxUploadMB"] = "1" });
        var client = factory.CreateClient();

        var (response, code) = await PostWithCodeAsync(client, Base64Body(Base64("a.txt", [1]), Base64("grande.bin", new byte[(1024 * 1024) + 10])));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_TOO_LARGE", code);
        Assert.Empty(factory.FileService.Uploads);
    }

    [Fact]
    public async Task Base64ConSaltosDeLinea_EnElLimite_SeAcepta()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["FileService:MaxUploadMB"] = "1" });
        var client = factory.CreateClient();
        var content = new byte[1024 * 1024];
        Random.Shared.NextBytes(content);
        var wrapped = Convert.ToBase64String(content, Base64FormattingOptions.InsertLineBreaks);

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(),
            Base64Body(new { fileName = "limite.bin", contentBase64 = wrapped, contentType = "application/pdf" }));

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Equal(content.Length, Assert.Single(factory.FileService.Uploads).Content.Length);
    }

    [Fact]
    public async Task Base64Vacio_400AttachmentInvalid_SinSubir()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var (response, code) = await PostWithCodeAsync(client, Base64Body(new { fileName = "a.txt", contentBase64 = " " }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_INVALID", code);
        Assert.Empty(factory.FileService.Uploads);
    }

    [Fact]
    public async Task FileIdRechazadoConBase64_DevuelveElCodigoDeAccess_SinSubir()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var (response, code) = await PostWithCodeAsync(client, Base64Body(Base64("a.txt", [1, 2, 3]), new { fileId = Guid.NewGuid() }));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("ATTACHMENT_NOT_FOUND", code);
        Assert.Empty(factory.FileService.Uploads);
    }

    [Fact]
    public async Task Base64_TotalSobreMaxAttachmentMB_400TooLarge_SinSubir()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["Limits:MaxAttachmentMB"] = "1" });
        var client = factory.CreateClient();
        var half = new byte[600 * 1024];

        var (response, code) = await PostWithCodeAsync(client, Base64Body(Base64("a.bin", half), Base64("b.bin", half)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_TOO_LARGE", code);
        Assert.Empty(factory.FileService.Uploads);
    }

    [Theory]
    [InlineData("a.png", null, "image/png")]
    [InlineData("a.xyz", null, "application/octet-stream")]
    [InlineData("a.pdf", "application/x-otro", "application/x-otro")]
    public async Task Base64_ElContentTypeSeSubeInferidoOTalCual(string fileName, string? contentType, string expected)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Base64Body(Base64(fileName, [1, 2, 3], contentType)));

        Assert.Equal(expected, Assert.Single(factory.FileService.Uploads).ContentType);
    }

    [Fact]
    public async Task Base64_ElFileNameLlegaTalCualALaSubida()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Base64Body(Base64("..\\..\\x.txt", "hola"u8.ToArray())));

        Assert.Equal("..\\..\\x.txt", Assert.Single(factory.FileService.Uploads).FileName);
    }

    [Theory]
    [InlineData("unavailable", 503, "FILE_SERVICE_UNAVAILABLE")]
    [InlineData("misconfigured", 503, "FILE_SERVICE_UNAVAILABLE")]
    [InlineData("toolarge", 400, "EMAIL_ATTACHMENT_TOO_LARGE")]
    [InlineData("rejected", 400, "EMAIL_ATTACHMENT_INVALID")]
    [InlineData("infected", 400, "EMAIL_ATTACHMENT_INVALID")]
    public async Task Base64_ErrorDeSubida_SeTraduceALaRespuesta(string scenario, int status, string expectedCode)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        factory.FileService.UploadFailure = scenario switch
        {
            "unavailable" => new FileServiceException(FileServiceError.Unavailable, 503, null, "x"),
            "misconfigured" => new FileServiceException(FileServiceError.Misconfigured, 403, "AUTH_SCOPE_MISSING", "x"),
            "toolarge" => new FileServiceException(FileServiceError.TooLarge, 413, null, "x"),
            "rejected" => new FileServiceException(FileServiceError.Rejected, 415, "FILE_TYPE_NOT_ALLOWED", "x"),
            _ => new FileServiceException(FileServiceError.Rejected, 422, "FILE_INFECTED", "virus-xyz"),
        };

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), Base64Body(Base64("a.txt", [1, 2, 3])));
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);

        Assert.Equal(status, (int)response.StatusCode);
        Assert.Equal(expectedCode, JsonDocument.Parse(text).RootElement.GetProperty("code").GetString());
        Assert.DoesNotContain("FILE_INFECTED", text, StringComparison.Ordinal);
        Assert.DoesNotContain("FILE_TYPE_NOT_ALLOWED", text, StringComparison.Ordinal);
        Assert.DoesNotContain("virus-xyz", text, StringComparison.Ordinal);
        if (status == 503)
        {
            Assert.Equal(TimeSpan.FromSeconds(30), response.Headers.RetryAfter?.Delta);
        }
    }

    [Theory]
    [InlineData("sha")]
    [InlineData("size")]
    public async Task Base64_RespuestaDeSubidaNoCoincide_503(string field)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        factory.FileService.UploadTransform = r => field == "sha" ? r with { Sha256 = new string('0', 64) } : r with { Size = r.Size + 1 };

        var (response, code) = await PostWithCodeAsync(client, Base64Body(Base64("a.txt", [1, 2, 3])));

        Assert.Equal(HttpStatusCode.ServiceUnavailable, response.StatusCode);
        Assert.Equal("FILE_SERVICE_UNAVAILABLE", code);
    }
}
