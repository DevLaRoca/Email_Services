using System.Globalization;
using System.Net;
using Mail.Test.Db;

namespace Mail.Test.Emails;

[Collection("db")]
public class EmailsQueryTests(LocalDbFixture db)
{
    private const string Skip = "LocalDB no disponible";

    private static object Simple(object? metadata = null, bool sensitive = false) => new
    {
        to = EmailApi.ToA,
        subject = "Asunto secreto",
        body = new { html = "<p>cuerpo secreto</p>" },
        sensitive,
        metadata,
    };

    [Fact]
    public async Task GetPropio_200SinCuerpo_AjenoEs404_AdminEs200()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple());

        var own = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Get, $"/v1/emails/{id}");
        var other = await EmailApi.SendAsync(client, DbApiFactory.KeyPortal, HttpMethod.Get, $"/v1/emails/{id}");
        var admin = await EmailApi.SendAsync(client, DbApiFactory.KeyAdmin, HttpMethod.Get, $"/v1/emails/{id}");

        Assert.Equal(HttpStatusCode.OK, own.StatusCode);
        var raw = await own.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        Assert.DoesNotContain("cuerpo secreto", raw, StringComparison.Ordinal);
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);
        Assert.Equal(HttpStatusCode.OK, admin.StatusCode);
    }

    [Fact]
    public async Task Busqueda_PorStatusFechasYMetadata_ConPaginacion()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var run = Guid.NewGuid().ToString("N");
        for (var i = 0; i < 3; i++)
        {
            await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple(new { taskCode = 57, run }));
        }

        await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple(new { taskCode = 58, run }));
        var from = Uri.EscapeDataString(DateTime.UtcNow.AddDays(-1).ToString("O", CultureInfo.InvariantCulture));
        var to = Uri.EscapeDataString(DateTime.UtcNow.AddDays(1).ToString("O", CultureInfo.InvariantCulture));

        var response = await EmailApi.SendAsync(
            client, TestApiFactory.SendKey, HttpMethod.Get,
            $"/v1/emails?status=Queued&from={from}&to={to}&metadata.taskCode=57&metadata.run={run}&pageSize=2");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await EmailApi.JsonAsync(response);
        Assert.Equal(3, json.GetProperty("total").GetInt32());
        Assert.Equal(2, json.GetProperty("items").GetArrayLength());
        Assert.Equal(2, json.GetProperty("pageSize").GetInt32());
    }

    [Fact]
    public async Task Busqueda_SourceAppAjenoSinAdmin_403()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();

        var response = await EmailApi.SendAsync(client, DbApiFactory.KeyPortal, HttpMethod.Get, "/v1/emails?sourceApp=tareas-programadas");

        Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
    }

    [Fact]
    public async Task Busqueda_CorreoSensible_AsuntoConfidencial()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var run = Guid.NewGuid().ToString("N");
        await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple(new { run }, sensitive: true));

        var response = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Get, $"/v1/emails?metadata.run={run}");

        var json = await EmailApi.JsonAsync(response);
        Assert.Equal("(confidencial)", json.GetProperty("items")[0].GetProperty("subject").GetString());
    }

    [Fact]
    public async Task Cancel_DeQueued_200Cancelled_YSegundoCancel_409()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple());

        var first = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Post, $"/v1/emails/{id}/cancel");
        var second = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Post, $"/v1/emails/{id}/cancel");

        Assert.Equal(HttpStatusCode.OK, first.StatusCode);
        Assert.Equal("Cancelled", (await EmailApi.JsonAsync(first)).GetProperty("status").GetString());
        Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
        Assert.Equal("EMAIL_INVALID_STATE", (await EmailApi.JsonAsync(second)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task Retry_DeQueued_409_YDeFailed_200Queued()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple());

        var queued = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Post, $"/v1/emails/{id}/retry");
        await db.ExecuteAsync($"UPDATE mail.EmailMessage SET Status = 'Failed', Attempts = 3, LastErrorCode = 'SMTP_AUTH' WHERE EmailId = '{id}'");
        var failed = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Post, $"/v1/emails/{id}/retry");

        Assert.Equal(HttpStatusCode.Conflict, queued.StatusCode);
        Assert.Equal(HttpStatusCode.OK, failed.StatusCode);
        var json = await EmailApi.JsonAsync(failed);
        Assert.Equal("Queued", json.GetProperty("status").GetString());
        Assert.Equal(0, json.GetProperty("attempts").GetInt32());
    }

    [Fact]
    public async Task Retry_DeFailedPurgado_409EmailPurged()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple());
        await db.ExecuteAsync($"UPDATE mail.EmailMessage SET Status = 'Failed', Body = NULL, LastErrorCode = 'SMTP_AUTH' WHERE EmailId = '{id}'");

        var response = await EmailApi.SendAsync(client, TestApiFactory.SendKey, HttpMethod.Post, $"/v1/emails/{id}/retry");

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Equal("EMAIL_PURGED", (await EmailApi.JsonAsync(response)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task RetryYCancel_DeOtraApp_404()
    {
        Assert.SkipUnless(db.Available, Skip);
        using var factory = new DbApiFactory(db.ConnectionString);
        var client = factory.CreateClient();
        var id = await EmailApi.CreateAsync(client, TestApiFactory.SendKey, Simple());

        var cancel = await EmailApi.SendAsync(client, DbApiFactory.KeyPortal, HttpMethod.Post, $"/v1/emails/{id}/cancel");
        var retry = await EmailApi.SendAsync(client, DbApiFactory.KeyPortal, HttpMethod.Post, $"/v1/emails/{id}/retry");

        Assert.Equal(HttpStatusCode.NotFound, cancel.StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, retry.StatusCode);
    }
}
