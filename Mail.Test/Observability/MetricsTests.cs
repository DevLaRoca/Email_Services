using System.Net;
using Mail.Test.Db;
using Mail.Test.Emails;

namespace Mail.Test.Observability;

[Collection("db")]
public sealed class MetricsTests(LocalDbFixture db)
{
    [Fact]
    public async Task Metrics_SinApiKey_ExponeEncoladosYCola()
    {
        Assert.SkipUnless(db.Available, "LocalDB no disponible");
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        await EmailApi.CreateAsync(client, TestApiFactory.SendKey, new
        {
            to = EmailApi.ToA,
            subject = "Hola",
            body = new { html = "<p>x</p>" },
        });

        var response = await client.GetAsync("/metrics", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.Contains("mail_enqueued_total", text, StringComparison.Ordinal);
        Assert.Contains("sourceApp=\"tareas-programadas\"", text, StringComparison.Ordinal);
        Assert.Contains("mail_queue_pending", text, StringComparison.Ordinal);
    }
}
