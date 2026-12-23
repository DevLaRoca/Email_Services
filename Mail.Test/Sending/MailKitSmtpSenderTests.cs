using Mail.Api.Sending;
using MailKit.Net.Smtp;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using MimeKit;

namespace Mail.Test.Sending;

public sealed class MailKitSmtpSenderTests
{
    [Fact]
    public async Task VariosCorreos_UsanUnaSolaConexion_HastaCloseAsync()
    {
        await using var server = MiniSmtpServer.Start();
        using var sender = NewSender(server.Port);
        var ct = TestContext.Current.CancellationToken;

        for (var i = 0; i < 3; i++)
        {
            using var message = Message("a@dominio.com");
            await sender.SendAsync(message, ct);
        }

        await sender.CloseAsync(ct);

        Assert.Equal(1, server.Connections);
        Assert.Equal(3, server.Delivered);
        Assert.Equal(1, server.Quits);
    }

    [Fact]
    public async Task DestinatarioRechazado_VaEnElResultado_YLaConexionSigue()
    {
        await using var server = MiniSmtpServer.Start(rejectRcpt: "malo@dominio.com");
        using var sender = NewSender(server.Port);
        var ct = TestContext.Current.CancellationToken;

        using var first = Message("a@dominio.com", "malo@dominio.com");
        var result = await sender.SendAsync(first, ct);
        using var second = Message("a@dominio.com");
        await sender.SendAsync(second, ct);

        var rejected = Assert.Single(result.Rejected);
        Assert.Equal("malo@dominio.com", rejected.Address);
        Assert.Equal(550, rejected.StatusCode);
        Assert.Equal(1, server.Connections);
    }

    [Fact]
    public async Task ErrorEnUnCorreo_LanzaParaEseCorreo_YElSiguienteAbreConexionNueva()
    {
        await using var server = MiniSmtpServer.Start(failMailNumber: 2);
        using var sender = NewSender(server.Port);
        var ct = TestContext.Current.CancellationToken;

        using var first = Message("a@dominio.com");
        await sender.SendAsync(first, ct);
        using var second = Message("b@dominio.com");
        var ex = await Assert.ThrowsAsync<SmtpCommandException>(() => sender.SendAsync(second, ct));
        using var third = Message("c@dominio.com");
        await sender.SendAsync(third, ct);

        Assert.Equal(451, (int)ex.StatusCode);
        Assert.Equal(2, server.Connections);
        Assert.Equal(2, server.Delivered);
    }

    [Fact]
    public async Task CloseAsync_SinConexion_NoHaceNada()
    {
        using var sender = NewSender(1);

        await sender.CloseAsync(TestContext.Current.CancellationToken);
    }

    private static MailKitSmtpSender NewSender(int port) => new(
        Options.Create(new SmtpOptions { Host = "127.0.0.1", Port = port, Security = "None", TimeoutMs = 5000 }),
        TimeProvider.System,
        NullLogger<MailKitSmtpSender>.Instance);

    private static MimeMessage Message(params string[] to)
    {
        var message = new MimeMessage();
        message.From.Add(MailboxAddress.Parse("from@dominio.com"));
        foreach (var address in to)
        {
            message.To.Add(MailboxAddress.Parse(address));
        }

        message.Subject = "Prueba";
        message.Body = new TextPart("plain") { Text = "hola" };
        return message;
    }
}
