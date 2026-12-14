using Mail.Api.Storage;
using Microsoft.AspNetCore.Http.Features;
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
        services.Configure<AttachmentsOptions>(configuration.GetSection("Attachments"));
        services.AddScoped<IEmailService, EmailService>();
        services.AddSingleton<IAttachmentStore, DiskAttachmentStore>();

        var maxMb = configuration.GetValue<int?>("Limits:MaxAttachmentMB") ?? new LimitsOptions().MaxAttachmentMB;
        const long Mb = 1024 * 1024;
        services.Configure<FormOptions>(o => o.MultipartBodyLengthLimit = (maxMb + 2) * Mb);
        // [RequestSizeLimit] no acepta valor dinámico: el tope del JSON con base64 (MaxAttachmentMB x 1.4 + 2 MB) se aplica a todo el servidor.
        services.Configure<KestrelServerOptions>(o => o.Limits.MaxRequestBodySize = (long)(maxMb * 1.4 * Mb) + (2 * Mb));
        return services;
    }
}
