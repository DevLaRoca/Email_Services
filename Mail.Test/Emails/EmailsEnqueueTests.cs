using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Mail.Api.Domain;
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
    }

    [Fact]
    public async Task MultipartQueSuperaElMaximo_400TooLarge_SinLeerElForm()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString, new Dictionary<string, string> { ["Limits:MaxAttachmentMB"] = "1" });
        var client = factory.CreateClient();

        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(JsonSerializer.Serialize(new { to = EmailApi.ToA, subject = "Hola", body = new { html = "<p>x</p>" } }), Encoding.UTF8, "application/json"), "email");
        form.Add(new ByteArrayContent(new byte[4 * 1024 * 1024]), "file1", "grande.bin"); // 4 MB > 1 MB + 2 MB de margen
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/emails") { Content = form };
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());

        var response = await client.SendAsync(request, TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_TOO_LARGE", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Theory]
    [InlineData("..\\..\\otro-reporte")]
    [InlineData("a/b")]
    public async Task RenderIdConFormatoInvalido_400AttachmentInvalid(string renderId)
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.PostAsync(client, TestApiFactory.SendKey, Guid.NewGuid().ToString(), new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
            attachments = new[] { new { fileName = "r.pdf", renderId } },
        });

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Equal("EMAIL_ATTACHMENT_INVALID", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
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

    [Fact]
    public async Task MismoArchivoPorMultipartYPorBase64_MismasFilasYContenido()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var content = Encoding.UTF8.GetBytes("contenido de prueba");

        var jsonId = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
            attachments = new[] { new { fileName = "nota.txt", contentType = "text/plain", contentBase64 = Convert.ToBase64String(content) } },
        });

        using var form = new MultipartFormDataContent();
        form.Add(
            new StringContent(
                JsonSerializer.Serialize(new
                {
                    to = EmailApi.ToA,
                    subject = "Hola",
                    body = new { html = "<p>x</p>" },
                    attachments = new[] { new { fileName = "nota.txt", contentType = "text/plain" } },
                }),
                Encoding.UTF8,
                "application/json"),
            "email");
        var filePart = new ByteArrayContent(content);
        filePart.Headers.ContentType = new("text/plain");
        form.Add(filePart, "file1", "nota.txt");
        using var request = new HttpRequestMessage(HttpMethod.Post, "/v1/emails") { Content = form };
        request.Headers.Add("X-Api-Key", TestApiFactory.SendKey);
        request.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString());
        var multipart = await client.SendAsync(request, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Accepted, multipart.StatusCode);
        var multipartId = (await EmailApi.JsonAsync(multipart)).GetProperty("id").GetGuid();

        async Task<EmailAttachment> LoadAsync(Guid id) =>
            await factory.WithDbAsync(ctx => ctx.EmailAttachments.AsNoTracking().SingleAsync(a => a.EmailId == id, TestContext.Current.CancellationToken));

        var fromJson = await LoadAsync(jsonId);
        var fromMultipart = await LoadAsync(multipartId);
        Assert.Equal(fromJson.FileName, fromMultipart.FileName);
        Assert.Equal(fromJson.ContentType, fromMultipart.ContentType);
        Assert.Equal(fromJson.SizeBytes, fromMultipart.SizeBytes);
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(factory.AttachmentsPath, fromJson.StorageRef), TestContext.Current.CancellationToken));
        Assert.Equal(content, await File.ReadAllBytesAsync(Path.Combine(factory.AttachmentsPath, fromMultipart.StorageRef), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task FileNameConPuntosYBarra_SeGuardaDentroDeAttachmentsPath()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
            attachments = new[] { new { fileName = "..\\..\\x.txt", contentBase64 = Convert.ToBase64String("hola"u8.ToArray()) } },
        });

        var attachment = await factory.WithDbAsync(ctx => ctx.EmailAttachments.AsNoTracking().SingleAsync(a => a.EmailId == id, TestContext.Current.CancellationToken));
        var root = Path.GetFullPath(factory.AttachmentsPath);
        var full = Path.GetFullPath(Path.Combine(root, attachment.StorageRef));
        Assert.StartsWith(root, full, StringComparison.OrdinalIgnoreCase);
        Assert.True(File.Exists(full));
    }
}
