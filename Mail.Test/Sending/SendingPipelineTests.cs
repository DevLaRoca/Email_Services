using System.Net;
using System.Text.Json;
using Mail.Api.Domain;
using Mail.Test.Db;
using Mail.Test.Emails;
using Microsoft.EntityFrameworkCore;

namespace Mail.Test.Sending;

[Collection("db")]
public class SendingPipelineTests
{
    private const string Skip = "LocalDB no disponible";

    private static readonly string[] CcB = ["b@x.com"];
    private static readonly string[] ToAMalo = ["a@x.com", "malo@x.com"];

    [Fact]
    public async Task Post_ElWorkerLoEnviaPorSmtp_YQuedaSent()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await using var server = MiniSmtpServer.Start();
        using var factory = new DbApiFactory(own.ConnectionString, WorkerSettings(server)) { RunWorker = true };
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            cc = CcB,
            subject = "Prueba ES-8",
            body = new { html = "<p>hola</p>" },
        });
        await WaitUntilAsync(factory, 1);

        var response = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Get, $"/v1/emails/{id}");
        var json = await EmailApi.JsonAsync(response);
        Assert.Equal("Sent", json.GetProperty("status").GetString());
        var sentTo = json.GetProperty("sentTo").EnumerateArray().Select(e => e.GetString()).ToList();
        Assert.Equal(2, sentTo.Count);
        Assert.Contains("a@x.com", sentTo);
        Assert.Contains("b@x.com", sentTo);
        var message = Assert.Single(server.Messages);
        Assert.Equal("Prueba ES-8", message.Subject);
        Assert.Equal("no-reply@dominio.com", message.MailFrom);
        Assert.Equal(2, message.Recipients.Count);
        Assert.Contains("a@x.com", message.Recipients);
        Assert.Contains("b@x.com", message.Recipients);
    }

    [Fact]
    public async Task DestinatarioRechazado_QuedaPartiallySent()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await using var server = MiniSmtpServer.Start(rejectRcpt: "malo@x.com");
        using var factory = new DbApiFactory(own.ConnectionString, WorkerSettings(server)) { RunWorker = true };
        var client = factory.CreateClient();

        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = ToAMalo,
            subject = "Rechazo ES-8",
            body = new { html = "<p>hola</p>" },
        });
        await WaitUntilAsync(factory, 1);

        var response = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Get, $"/v1/emails/{id}");
        var json = await EmailApi.JsonAsync(response);
        Assert.Equal("PartiallySent", json.GetProperty("status").GetString());
        Assert.Contains("malo@x.com", json.GetProperty("failedRecipients").EnumerateArray().Select(e => e.GetString()));
        var message = Assert.Single(server.Messages);
        Assert.Equal(["a@x.com"], message.Recipients);
    }

    [Fact]
    public async Task DosWorkers_EnParalelo_NoDuplicanEnvios()
    {
        const int rounds = 3;
        const int perRound = 30;
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        await using var server = MiniSmtpServer.Start();
        using var enqueuer = new DbApiFactory(own.ConnectionString);
        var client = enqueuer.CreateClient();
        var settings = WorkerSettings(server);

        for (var round = 1; round <= rounds; round++)
        {
            for (var i = 0; i < perRound; i++)
            {
                await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
                {
                    to = EmailApi.ToA,
                    subject = $"Ronda {round} Correo {i:000}",
                    body = new { html = "<p>hola</p>" },
                });
            }

            var first = new DbApiFactory(own.ConnectionString, settings) { RunWorker = true };
            var second = new DbApiFactory(own.ConnectionString, settings) { RunWorker = true };
            try
            {
                await Task.WhenAll(Task.Run(() => first.CreateClient(), TestContext.Current.CancellationToken), Task.Run(() => second.CreateClient(), TestContext.Current.CancellationToken));
                await WaitUntilAsync(enqueuer, round * perRound);
            }
            finally
            {
                await first.DisposeAsync();
                await second.DisposeAsync();
            }
        }

        var messages = server.Messages;
        Assert.Equal(rounds * perRound, messages.Count);
        Assert.Equal(rounds * perRound, messages.Select(m => m.Subject).Distinct().Count());
        var pending = await enqueuer.WithDbAsync(ctx => ctx.EmailMessages.CountAsync(
            e => e.Status == EmailStatus.Queued || e.Status == EmailStatus.Sending, TestContext.Current.CancellationToken));
        Assert.Equal(0, pending);
    }

    private static Dictionary<string, string> WorkerSettings(MiniSmtpServer server) => new()
    {
        ["Sending:Enabled"] = "true",
        ["Smtp:Host"] = "127.0.0.1",
        ["Smtp:Port"] = server.Port.ToString(System.Globalization.CultureInfo.InvariantCulture),
        ["Smtp:Security"] = "None",
        ["Smtp:User"] = "",
        ["Smtp:Password"] = "",
        ["Smtp:FromAddress"] = "no-reply@dominio.com",
        ["Smtp:TimeoutMs"] = "5000",
        ["TestMode:RedirectTo"] = "",
        ["Sending:PollIntervalSeconds"] = "1",
        ["Sending:BatchSize"] = "5",
        ["Sending:MaxPerMinute"] = "10000",
    };

    private static async Task<LocalDbFixture> OwnDbAsync()
    {
        var own = new LocalDbFixture();
        await own.InitializeAsync();
        return own;
    }

    private static async Task WaitUntilAsync(DbApiFactory factory, int expectedFinal)
    {
        var ct = TestContext.Current.CancellationToken;
        var deadline = DateTime.UtcNow.AddSeconds(60);
        Dictionary<EmailStatus, int> counts;
        while (true)
        {
            counts = await factory.WithDbAsync(async ctx =>
                (await ctx.EmailMessages.AsNoTracking().GroupBy(e => e.Status).Select(g => new { g.Key, Count = g.Count() }).ToListAsync(ct))
                .ToDictionary(x => x.Key, x => x.Count));
            var final = counts.Where(c => c.Key is not (EmailStatus.Queued or EmailStatus.Sending)).Sum(c => c.Value);
            if (final >= expectedFinal)
            {
                return;
            }

            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail("Tiempo agotado esperando el envío: " + string.Join(", ", counts.Select(c => $"{c.Key}={c.Value}")));
            }

            await Task.Delay(200, ct);
        }
    }
}
