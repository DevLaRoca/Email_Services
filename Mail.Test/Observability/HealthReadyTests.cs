using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Mail.Api.Domain;
using Mail.Api.Sending;
using Mail.Api.Storage;
using Mail.Test.Db;
using Microsoft.Extensions.DependencyInjection;

namespace Mail.Test.Observability;

public sealed class HealthReadyTests
{
    private const string Skip = "LocalDB no disponible";

    private static readonly Dictionary<string, string> SmtpConfigured = new() { ["Smtp:Host"] = "smtp.test" };

    [Fact]
    public async Task TodoSano_200ConLosTresChecks_SinApiKey()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString, SmtpConfigured);

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Healthy", json.GetProperty("status").GetString());
        var checks = json.GetProperty("checks");
        Assert.Equal("Healthy", checks.GetProperty("database").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("smtp").GetProperty("status").GetString());
        Assert.Equal("Healthy", checks.GetProperty("queue").GetProperty("status").GetString());
        Assert.False(checks.TryGetProperty("storage", out _));
        Assert.True(checks.GetProperty("database").TryGetProperty("ms", out _));
        Assert.Equal(0, checks.GetProperty("queue").GetProperty("oldestPendingSeconds").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(json.GetProperty("version").GetString()));
    }

    [Fact]
    public async Task FileServiceCaido_200ConFileServiceDegraded()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString, SmtpConfigured);
        factory.FileService.ProbeResult = FileServiceProbe.Unavailable;

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("Degraded", json.GetProperty("status").GetString());
        Assert.Equal("Degraded", json.GetProperty("checks").GetProperty("fileservice").GetProperty("status").GetString());
    }

    [Fact]
    public async Task SmtpCaido_503ConError()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString, SmtpConfigured);
        ((FakeSmtpProbe)factory.Services.GetRequiredService<ISmtpProbe>()).Fail = new IOException("Connection refused");

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("Unhealthy", json.GetProperty("status").GetString());
        var smtp = json.GetProperty("checks").GetProperty("smtp");
        Assert.Equal("Unhealthy", smtp.GetProperty("status").GetString());
        Assert.Equal("SMTP_CONNECTION: No se pudo conectar con el servidor de correo", smtp.GetProperty("error").GetString());
    }

    [Fact]
    public async Task SmtpSinConfigurar_503()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString);

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        Assert.Equal("SMTP no configurado", json.GetProperty("checks").GetProperty("smtp").GetProperty("error").GetString());
    }

    [Fact]
    public async Task ColaAtascada_503ConAntiguedad()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString, SmtpConfigured);
        await SeedQueuedAsync(factory, DateTime.UtcNow.AddSeconds(-1000));

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.ServiceUnavailable, status);
        var queue = json.GetProperty("checks").GetProperty("queue");
        Assert.Equal("Unhealthy", queue.GetProperty("status").GetString());
        Assert.True(queue.GetProperty("oldestPendingSeconds").GetInt32() >= 1000);
    }

    [Fact]
    public async Task ReintentoProgramadoAFuturo_ColaSana()
    {
        await using var own = await OwnDbAsync();
        Assert.SkipUnless(own.Available, Skip);
        using var factory = new DbApiFactory(own.ConnectionString, SmtpConfigured);
        await SeedQueuedAsync(factory, DateTime.UtcNow.AddHours(6));

        var (status, json) = await GetReadyAsync(factory);

        Assert.Equal(HttpStatusCode.OK, status);
        var queue = json.GetProperty("checks").GetProperty("queue");
        Assert.Equal("Healthy", queue.GetProperty("status").GetString());
        Assert.Equal(0, queue.GetProperty("oldestPendingSeconds").GetInt32());
    }

    private static async Task<LocalDbFixture> OwnDbAsync()
    {
        var own = new LocalDbFixture();
        await own.InitializeAsync();
        return own;
    }

    private static async Task<(HttpStatusCode Status, JsonElement Json)> GetReadyAsync(DbApiFactory factory)
    {
        var response = await factory.CreateClient().GetAsync("/health/ready", TestContext.Current.CancellationToken);
        var json = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        return (response.StatusCode, json);
    }

    private static Task<int> SeedQueuedAsync(DbApiFactory factory, DateTime nextAttemptAt) => factory.WithDbAsync(async context =>
    {
        context.EmailMessages.Add(new EmailMessage
        {
            EmailId = Guid.NewGuid(),
            SourceApp = "tareas-programadas",
            ApiClientId = 1,
            IdempotencyKey = Guid.NewGuid().ToString("N"),
            Subject = "Asunto",
            Body = "<p>Hola</p>",
            Status = EmailStatus.Queued,
            NextAttemptAt = nextAttemptAt,
            Recipients = [new EmailRecipient { Address = "a@dominio.com", Kind = RecipientKind.To }],
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        return 0;
    });
}
