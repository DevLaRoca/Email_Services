using Mail.Api.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Microsoft.AspNetCore.Server.Kestrel.Core;

namespace Mail.Api.Emails;

public sealed class LimitsOptions
{
    public int MaxAttachmentMB { get; set; } = 15;
    public int MaxIdempotencyKeyLength { get; set; } = 200;
}

public static class EmailsSetup
{
    public static IServiceCollection AddMailEmails(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<LimitsOptions>(configuration.GetSection("Limits"));
        services.AddScoped<IEmailService, EmailService>();

        services.AddOptions<FileServiceOptions>().Bind(configuration.GetSection("FileService")).ValidateOnStart();
        services.AddSingleton<IValidateOptions<FileServiceOptions>, FileServiceOptionsValidator>();
        // Sin redirects: HttpClient reenviaría X-Api-Key al host de destino. Un 3xx se trata como mala configuración.
        // PooledConnectionLifetime: el check de salud (singleton) retiene el cliente y así sigue los cambios de DNS.
        services.AddHttpClient<IFileServiceClient, FileServiceClient>()
            .ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
            {
                AllowAutoRedirect = false,
                PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            });
        services.TryAddSingleton(TimeProvider.System);

        var maxMb = configuration.GetValue<int?>("Limits:MaxAttachmentMB") ?? new LimitsOptions().MaxAttachmentMB;
        const long Mb = 1024 * 1024;
        // [RequestSizeLimit] no acepta valor dinámico: el tope del JSON con base64 (MaxAttachmentMB x 1.4 + 2 MB) se aplica a todo el servidor.
        // El mismo tope en Kestrel (servicio de Windows) y en IIS (in-process); en IIS además rige
        // requestLimits/maxAllowedContentLength del web.config (30 000 000 bytes por defecto).
        var maxBody = (long)(maxMb * 1.4 * Mb) + (2 * Mb);
        services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = maxBody);
        services.Configure<IISServerOptions>(o => o.MaxRequestBodySize = maxBody);
        return services;
    }
}
