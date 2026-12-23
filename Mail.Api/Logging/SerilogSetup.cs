using System.Globalization;
using System.Reflection;
using Serilog;

namespace Mail.Api.Logging;

public static class SerilogSetup
{
    public static WebApplicationBuilder AddMailSerilog(this WebApplicationBuilder builder)
    {
        var environmentName = builder.Environment.EnvironmentName;
        var version = (typeof(SerilogSetup).Assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
            .Split('+')[0];

        builder.Services.AddSerilog((services, cfg) =>
        {
            var configuration = services.GetRequiredService<IConfiguration>();

            cfg.ReadFrom.Configuration(configuration)
                .Enrich.FromLogContext()
                .Enrich.WithMachineName()
                .Enrich.WithProperty("Service", "mail-services")
                .Enrich.WithProperty("ServiceVersion", version)
                .Enrich.WithProperty("Environment", environmentName)
                .WriteTo.Console(formatProvider: CultureInfo.InvariantCulture);

            var seqUrl = configuration["Seq:ServerUrl"];
            if (!string.IsNullOrWhiteSpace(seqUrl))
            {
                var seqKey = configuration["Seq:ApiKey"];
                cfg.WriteTo.Seq(seqUrl, apiKey: string.IsNullOrWhiteSpace(seqKey) ? null : seqKey, formatProvider: CultureInfo.InvariantCulture);
            }

            var filePath = configuration["Logging:File:Path"];
            if (!string.IsNullOrWhiteSpace(filePath))
            {
                var fullPath = Path.IsPathRooted(filePath) ? filePath : Path.Combine(AppContext.BaseDirectory, filePath);
                var retained = configuration.GetValue("Logging:File:RetainedDays", 30);
                cfg.WriteTo.File(fullPath, rollingInterval: RollingInterval.Day, retainedFileCountLimit: retained, formatProvider: CultureInfo.InvariantCulture);
            }
        });

        return builder;
    }
}
