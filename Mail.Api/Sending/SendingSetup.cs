using Mail.Api.Storage;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mail.Api.Sending;

public static class SendingSetup
{
    public static IServiceCollection AddMailSending(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<SmtpOptions>(configuration.GetSection("Smtp"));
        services.Configure<SendingOptions>(configuration.GetSection("Sending"));
        services.Configure<TestModeOptions>(configuration.GetSection("TestMode"));
        services.Configure<ReportsOptions>(configuration.GetSection("Reports"));
        services.Configure<LayoutOptions>(configuration.GetSection("Layout"));
        services.AddSingleton<IReportFileSource, FolderReportFileSource>();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<SendThrottle>();
        services.AddSingleton<ISmtpSender, MailKitSmtpSender>();
        services.AddSingleton<ISmtpProbe, MailKitSmtpProbe>();
        services.AddScoped<MimeMessageFactory>();
        services.AddScoped<EmailDispatcher>();
        services.AddHostedService<EmailWorker>();
        return services;
    }
}
