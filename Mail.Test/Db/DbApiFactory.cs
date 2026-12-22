using Mail.Api.Data;
using Mail.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mail.Test.Db;

public sealed class DbApiFactory : WebApplicationFactory<Program>
{
    public const string KeyPortal = "key-portal";
    public const string KeyAdmin = "key-admin";

    private readonly string _connectionString;
    private readonly IReadOnlyDictionary<string, string> _settings;

    public DbApiFactory(string connectionString, IReadOnlyDictionary<string, string>? settings = null)
    {
        _connectionString = connectionString;
        _settings = settings ?? new Dictionary<string, string>();
        AttachmentsPath = Path.Combine(Path.GetTempPath(), "mail-test-attachments-" + Guid.NewGuid().ToString("N"));
    }

    public Mail.Test.Storage.FakeFileServiceClient FileService { get; } = new();

    public bool RunWorker { get; init; }

    public string AttachmentsPath { get; }

    public FakeApiClientStore Store { get; } = new FakeApiClientStore()
        .Add(TestApiFactory.SendKey, new ApiClientIdentity(1, "tareas-programadas", true, false))
        .Add(TestApiFactory.SendKeyRotated, new ApiClientIdentity(2, "tareas-programadas", true, false))
        .Add(TestApiFactory.NoSendKey, new ApiClientIdentity(3, "solo-lectura", false, false))
        .Add(KeyPortal, new ApiClientIdentity(4, "portal-clientes", true, false))
        .Add(KeyAdmin, new ApiClientIdentity(5, "datainsight", true, true));

    public async Task<T> WithDbAsync<T>(Func<MailDbContext, Task<T>> action)
    {
        using var scope = Services.CreateScope();
        return await action(scope.ServiceProvider.GetRequiredService<MailDbContext>());
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("ConnectionStrings:Mail", _connectionString);
        builder.UseSetting("Attachments:Path", AttachmentsPath);
        builder.UseSetting("Seq:ServerUrl", "");

        // El host de pruebas corre en Development y carga los user-secrets del desarrollador (Smtp:*):
        // sin esto el worker real enviaría por el SMTP de la empresa los correos de la base de pruebas.
        builder.UseSetting("Sending:Enabled", "false");
        builder.UseSetting("Smtp:Host", "");
        builder.UseSetting("Retention:Enabled", "false");
        builder.UseSetting("Logging:File:Path", "");
        foreach (var (key, value) in _settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IApiClientStore>(Store);
            services.AddSingleton<Mail.Api.Storage.IFileServiceClient>(FileService);
            var workers = RunWorker
                ? new[] { typeof(Mail.Api.Observability.QueueStatsRefresher), typeof(Mail.Api.Retention.RetentionWorker) }
                : new[] { typeof(Mail.Api.Sending.EmailWorker), typeof(Mail.Api.Observability.QueueStatsRefresher), typeof(Mail.Api.Retention.RetentionWorker) };
            foreach (var worker in services.Where(d => d.ImplementationType is not null && workers.Contains(d.ImplementationType)).ToList())
            {
                services.Remove(worker);
            }

            services.AddSingleton<Mail.Api.Sending.ISmtpProbe>(new Mail.Test.Observability.FakeSmtpProbe());
        });
    }

    protected override void Dispose(bool disposing)
    {
        base.Dispose(disposing);
        if (disposing && Directory.Exists(AttachmentsPath))
        {
            Directory.Delete(AttachmentsPath, recursive: true);
        }
    }
}
