using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Mail.Test.Sending;

internal sealed record SmtpCapture(string MailFrom, IReadOnlyList<string> Recipients, string? Subject);

/// Servidor SMTP mínimo (sin TLS, sin AUTH, sin PIPELINING) para probar el manejo de la conexión.
internal sealed class MiniSmtpServer : IAsyncDisposable
{
    private readonly TcpListener listener;
    private readonly CancellationTokenSource stop = new();
    private readonly string? rejectRcpt;
    private readonly int failMailNumber;
    private readonly Task loop;
    private readonly object gate = new();
    private readonly List<SmtpCapture> messages = [];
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

    public IReadOnlyList<SmtpCapture> Messages
    {
        get
        {
            lock (gate)
            {
                return [.. messages];
            }
        }
    }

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

    private static string Between(string line)
    {
        var start = line.IndexOf('<');
        var end = line.IndexOf('>', start + 1);
        return start >= 0 && end > start ? line[(start + 1)..end] : string.Empty;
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
                var mailFrom = string.Empty;
                var recipients = new List<string>();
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
                        mailFrom = Between(line);
                        recipients = [];
                        var number = Interlocked.Increment(ref mails);
                        await writer.WriteLineAsync(number == failMailNumber ? "451 4.3.0 intente luego" : "250 OK");
                    }
                    else if (command.StartsWith("RCPT TO", StringComparison.Ordinal))
                    {
                        var rejected = rejectRcpt is not null && line.Contains(rejectRcpt, StringComparison.OrdinalIgnoreCase);
                        if (!rejected)
                        {
                            recipients.Add(Between(line));
                        }

                        await writer.WriteLineAsync(rejected ? "550 5.1.1 no existe" : "250 OK");
                    }
                    else if (command == "RSET")
                    {
                        mailFrom = string.Empty;
                        recipients = [];
                        await writer.WriteLineAsync("250 OK");
                    }
                    else if (command == "DATA")
                    {
                        await writer.WriteLineAsync("354 fin con .");
                        string? subject = null;
                        var inHeaders = true;
                        while (await reader.ReadLineAsync(stop.Token) is { } data && data != ".")
                        {
                            if (inHeaders)
                            {
                                if (data.Length == 0)
                                {
                                    inHeaders = false;
                                }
                                else if (subject is null && data.StartsWith("Subject:", StringComparison.OrdinalIgnoreCase))
                                {
                                    subject = data["Subject:".Length..].Trim();
                                }
                            }
                        }

                        lock (gate)
                        {
                            messages.Add(new SmtpCapture(mailFrom, recipients, subject));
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
