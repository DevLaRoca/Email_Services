using Mail.Api.Security;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace Mail.Test;

public sealed class TestApiFactory : WebApplicationFactory<Program>
{
    public const string SendKey = "key-send-1";
    public const string SendKeyRotated = "key-send-2";
    public const string NoSendKey = "key-nosend";

    public FakeApiClientStore Store { get; } = new FakeApiClientStore()
        .Add(SendKey, new ApiClientIdentity(1, "tareas-programadas", true, false))
        .Add(SendKeyRotated, new ApiClientIdentity(2, "tareas-programadas", true, false))
        .Add(NoSendKey, new ApiClientIdentity(3, "solo-lectura", false, false));

    public Mail.Test.Storage.FakeFileServiceClient FileService { get; } = new();

    public string? EnvironmentName { get; init; }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        if (EnvironmentName is not null)
        {
            builder.UseEnvironment(EnvironmentName);
        }

        builder.UseSetting("ConnectionStrings:Mail", "");
        builder.UseSetting("Seq:ServerUrl", "");

        // El host de pruebas corre en Development y carga los user-secrets del desarrollador (Smtp:*):
        // sin esto el worker real enviaría por el SMTP de la empresa los correos de la base de pruebas.
        builder.UseSetting("Sending:Enabled", "false");
        builder.UseSetting("Smtp:Host", "");
        builder.UseSetting("Retention:Enabled", "false");
        builder.UseSetting("Logging:File:Path", "");

        // En Production FileService:BaseUrl y ApiKey son obligatorias al arrancar; los tests usan el cliente falso,
        // así que basta un valor sintáctico (no se llama a ninguna URL real).
        builder.UseSetting("FileService:BaseUrl", "http://fileservice.test");
        builder.UseSetting("FileService:ApiKey", "test-key");
        builder.ConfigureTestServices(services =>
        {
            services.AddSingleton<IApiClientStore>(Store);
            services.AddSingleton<Mail.Api.Storage.IFileServiceClient>(FileService);
            var workers = new[] { typeof(Mail.Api.Sending.EmailWorker), typeof(Mail.Api.Observability.QueueStatsRefresher), typeof(Mail.Api.Retention.RetentionWorker) };
            foreach (var worker in services.Where(d => d.ImplementationType is not null && workers.Contains(d.ImplementationType)).ToList())
            {
                services.Remove(worker);
            }

            services.AddSingleton<Mail.Api.Sending.ISmtpProbe>(new Mail.Test.Observability.FakeSmtpProbe());
        });
    }
}
