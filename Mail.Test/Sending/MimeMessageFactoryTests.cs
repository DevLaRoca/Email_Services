using System.Text;
using Mail.Api.Domain;
using Mail.Api.Sending;
using Mail.Api.Storage;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Mail.Test.Sending;

public sealed class MimeMessageFactoryTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mail-factory-" + Guid.NewGuid().ToString("N"));
    private readonly DiskAttachmentStore store;
    private readonly Mail.Test.Storage.FakeFileServiceClient fileService = new();
    private readonly FileServiceBatchCache cache;
    private readonly Mail.Test.Storage.FakeMeterFactory meters = new();

    public MimeMessageFactoryTests()
    {
        store = new DiskAttachmentStore(Options.Create(new AttachmentsOptions { Path = folder }));
        cache = new FileServiceBatchCache(fileService, Options.Create(new Mail.Api.Storage.FileServiceOptions()), new Mail.Api.Observability.MailMetrics(meters), Microsoft.Extensions.Logging.Abstractions.NullLogger<FileServiceBatchCache>.Instance);
    }

    public void Dispose()
    {
        cache.DisposeAsync().AsTask().GetAwaiter().GetResult();
        meters.Dispose();
        if (Directory.Exists(folder))
        {
            Directory.Delete(folder, true);
        }
    }

    private MimeMessageFactory NewFactory(string defaultSignature = "Departamento de Sistemas") =>
        new(store, Options.Create(new LayoutOptions { DefaultSignature = defaultSignature }));

    private static TestModeResult Plain(EmailMessage email) => new(
        false, email.Subject, email.Recipients.Select(r => (r.Address, r.Kind)).ToList(), null);

    private static EmailMessage NewEmail() => new()
    {
        Subject = "Asunto",
        Body = "<p>Hola</p>",
        Recipients =
        [
            new EmailRecipient { Address = "a@dominio.com", Kind = RecipientKind.To },
            new EmailRecipient { Address = "c@dominio.com", Kind = RecipientKind.Cc },
            new EmailRecipient { Address = "b@dominio.com", Kind = RecipientKind.Bcc },
        ],
    };

    private async Task<string> SaveAsync(string name)
    {
        using var content = new MemoryStream(Encoding.UTF8.GetBytes("contenido"));
        var saved = await store.SaveAsync(Guid.NewGuid(), 0, name, content, TestContext.Current.CancellationToken);
        return saved.StorageRef;
    }

    [Fact]
    public async Task Build_ArmaRemitenteDestinatariosYAsunto()
    {
        var email = NewEmail();

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", "Remitente", Plain(email), cache, TestContext.Current.CancellationToken);

        Assert.Equal("from@dominio.com", message.From.Mailboxes.Single().Address);
        Assert.Equal("Remitente", message.From.Mailboxes.Single().Name);
        Assert.Equal("a@dominio.com", message.To.Mailboxes.Single().Address);
        Assert.Equal("c@dominio.com", message.Cc.Mailboxes.Single().Address);
        Assert.Equal("b@dominio.com", message.Bcc.Mailboxes.Single().Address);
        Assert.Equal("Asunto", message.Subject);
        Assert.Contains("LRGT", message.HtmlBody);
        Assert.Contains("<p>Hola</p>", message.HtmlBody);
    }

    [Fact]
    public async Task Build_AdjuntoEInline_VanEnSuLugar()
    {
        var email = NewEmail();
        email.Attachments.Add(new EmailAttachment { FileName = "a.txt", ContentType = "text/plain", StorageKind = AttachmentStorageKind.Disk, StorageRef = await SaveAsync("a.txt") });
        email.Attachments.Add(new EmailAttachment { FileName = "logo.png", ContentType = "image/png", Inline = true, ContentId = "logo1", StorageKind = AttachmentStorageKind.Disk, StorageRef = await SaveAsync("logo.png") });

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken);

        Assert.Equal("a.txt", Assert.Single(message.Attachments).ContentDisposition?.FileName);
        Assert.Contains(message.BodyParts, p => p.ContentId == "logo1");

        // El archivo ya se cerró al armar el mensaje: el contenido tiene que haberse copiado.
        using var written = new MemoryStream();
        message.WriteTo(written, TestContext.Current.CancellationToken);
        var attachment = Assert.IsAssignableFrom<MimeKit.MimePart>(Assert.Single(message.Attachments));
        using var decoded = new MemoryStream();
        Assert.NotNull(attachment.Content);
        attachment.Content.DecodeTo(decoded, TestContext.Current.CancellationToken);
        Assert.Equal("contenido", Encoding.UTF8.GetString(decoded.ToArray()));
    }

    [Fact]
    public async Task Build_ArchivoInexistente_Lanza()
    {
        var email = NewEmail();
        email.Attachments.Add(new EmailAttachment { FileName = "x.txt", ContentType = "text/plain", StorageKind = AttachmentStorageKind.Disk, StorageRef = "2026/12/no-existe.txt" });

        await Assert.ThrowsAsync<AttachmentUnavailableException>(() => NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Build_Corporativo_ModoPruebaVaDentroDelDiseno()
    {
        var email = NewEmail();
        var routing = new TestModeResult(true, "[PRUEBA] Asunto", [("t@dominio.com", RecipientKind.To)], "<p>CORREO DE PRUEBA</p>");

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", null, routing, cache, TestContext.Current.CancellationToken);

        var html = message.HtmlBody!;
        var logo = html.IndexOf("LRGT", StringComparison.Ordinal);
        var note = html.IndexOf("CORREO DE PRUEBA", StringComparison.Ordinal);
        var content = html.IndexOf("<p>Hola</p>", StringComparison.Ordinal);
        Assert.True(logo >= 0 && logo < note && note < content);
    }

    [Fact]
    public async Task Build_Ninguno_CuerpoSinDiseno()
    {
        var email = NewEmail();
        email.Layout = EmailLayout.Ninguno;

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken);

        Assert.Equal("<p>Hola</p>", message.HtmlBody);
    }

    private static EmailAttachment FileServiceAttachment(Guid id, byte[] content, string? sha256 = null, bool inline = false) => new()
    {
        FileName = "r.pdf",
        ContentType = "application/pdf",
        StorageKind = AttachmentStorageKind.FileService,
        StorageRef = id.ToString("D"),
        Sha256 = sha256 ?? Mail.Test.Storage.FakeFileServiceClient.Sha256Of(content),
        Inline = inline,
        ContentId = inline ? "logo" : null,
    };

    [Fact]
    public async Task Build_AdjuntoFileServiceConHashIgual_VaConElNombreDelPedido()
    {
        var content = Encoding.UTF8.GetBytes("pdf-falso");
        var id = fileService.AddFile(content);
        var email = NewEmail();
        email.Attachments.Add(FileServiceAttachment(id, content));

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken);

        var attachment = Assert.IsAssignableFrom<MimePart>(Assert.Single(message.Attachments));
        Assert.Equal("r.pdf", attachment.ContentDisposition?.FileName);
        using var decoded = new MemoryStream();
        Assert.NotNull(attachment.Content);
        attachment.Content.DecodeTo(decoded, TestContext.Current.CancellationToken);
        Assert.Equal("pdf-falso", Encoding.UTF8.GetString(decoded.ToArray()));
    }

    [Fact]
    public async Task Build_AdjuntoFileServiceConHashDistinto_LanzaCorrupto()
    {
        var content = Encoding.UTF8.GetBytes("pdf-falso");
        var id = fileService.AddFile(content);
        var email = NewEmail();
        email.Attachments.Add(FileServiceAttachment(id, content, new string('0', 64)));

        await Assert.ThrowsAsync<AttachmentCorruptException>(() => NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Build_AdjuntoFileServiceInline_LlevaElContentId()
    {
        var content = Encoding.UTF8.GetBytes("png-falso");
        var id = fileService.AddFile(content, "logo.png", "image/png");
        var email = NewEmail();
        email.Attachments.Add(FileServiceAttachment(id, content, inline: true));

        using var message = await NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken);

        Assert.Contains(message.BodyParts.OfType<MimePart>(), p => p.ContentId == "logo");
    }

    [Fact]
    public async Task Build_AdjuntoFileServiceNoDisponible_LanzaFileServiceException()
    {
        fileService.OpenFailure = new FileServiceException(FileServiceError.Unavailable, 503, null, "caído");
        var email = NewEmail();
        email.Attachments.Add(FileServiceAttachment(Guid.NewGuid(), [1]));

        await Assert.ThrowsAsync<FileServiceException>(() => NewFactory().BuildAsync(email, "from@dominio.com", null, Plain(email), cache, TestContext.Current.CancellationToken));
    }
}
