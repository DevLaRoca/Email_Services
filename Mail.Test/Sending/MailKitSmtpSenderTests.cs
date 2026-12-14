using System.Net;
using System.Net.Sockets;
using System.Text;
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

    /// Servidor SMTP mínimo (sin TLS, sin AUTH, sin PIPELINING) para probar el manejo de la conexión.
    private sealed class MiniSmtpServer : IAsyncDisposable
    {
        private readonly TcpListener listener;
        private readonly CancellationTokenSource stop = new();
        private readonly string? rejectRcpt;
        private readonly int failMailNumber;
        private readonly Task loop;
        private int connections;
        private int delivered;
        private int quits;
        private int mails;

        private MiniSmtpServer(string? rejectRcpt, int failMailNumber)
        {
            this.rejectRcpt = rejectRcpt;
            this.failMailNumber = failMailNumber;
            listener = new TcpListener(IPAddress.Loopback, 0);
            listener.Start();
            loop = AcceptAsync();
        }

        public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

        public int Connections => Volatile.Read(ref connections);

        public int Delivered => Volatile.Read(ref delivered);

        public int Quits => Volatile.Read(ref quits);

        public static MiniSmtpServer Start(string? rejectRcpt = null, int failMailNumber = 0) => new(rejectRcpt, failMailNumber);

        public async ValueTask DisposeAsync()
        {
            await stop.CancelAsync();
            listener.Stop();
            try
            {
                await loop;
            }
            catch (Exception ex) when (ex is OperationCanceledException or SocketException or ObjectDisposedException)
            {
            }

            stop.Dispose();
        }

        private async Task AcceptAsync()
        {
            while (!stop.IsCancellationRequested)
            {
                var tcp = await listener.AcceptTcpClientAsync(stop.Token);
                Interlocked.Increment(ref connections);
                _ = Task.Run(() => ServeAsync(tcp), stop.Token);
            }
        }

        private async Task ServeAsync(TcpClient tcp)
        {
            using (tcp)
            {
                try
                {
                    var stream = tcp.GetStream();
                    using var reader = new StreamReader(stream, Encoding.ASCII);
                    await using var writer = new StreamWriter(stream, Encoding.ASCII) { NewLine = "\r\n", AutoFlush = true };
                    await writer.WriteLineAsync("220 localhost");
                    while (await reader.ReadLineAsync(stop.Token) is { } line)
                    {
                        var command = line.ToUpperInvariant();
                        if (command.StartsWith("EHLO", StringComparison.Ordinal) || command.StartsWith("HELO", StringComparison.Ordinal))
                        {
                            await writer.WriteLineAsync("250 localhost");
                        }
                        else if (command.StartsWith("MAIL FROM", StringComparison.Ordinal))
                        {
                            var number = Interlocked.Increment(ref mails);
                            await writer.WriteLineAsync(number == failMailNumber ? "451 4.3.0 intente luego" : "250 OK");
                        }
                        else if (command.StartsWith("RCPT TO", StringComparison.Ordinal))
                        {
                            var rejected = rejectRcpt is not null && line.Contains(rejectRcpt, StringComparison.OrdinalIgnoreCase);
                            await writer.WriteLineAsync(rejected ? "550 5.1.1 no existe" : "250 OK");
                        }
                        else if (command == "DATA")
                        {
                            await writer.WriteLineAsync("354 fin con .");
                            while (await reader.ReadLineAsync(stop.Token) is { } data && data != ".")
                            {
                            }

                            Interlocked.Increment(ref delivered);
                            await writer.WriteLineAsync("250 OK aceptado");
                        }
                        else if (command == "QUIT")
                        {
                            Interlocked.Increment(ref quits);
                            await writer.WriteLineAsync("221 adios");
                            return;
                        }
                        else
                        {
                            await writer.WriteLineAsync("250 OK");
                        }
                    }
                }
                catch (Exception ex) when (ex is IOException or OperationCanceledException or ObjectDisposedException)
                {
                }
            }
        }
    }
}
