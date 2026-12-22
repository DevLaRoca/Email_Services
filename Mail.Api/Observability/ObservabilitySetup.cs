using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using OpenTelemetry.Metrics;

namespace Mail.Api.Observability;

public static class ObservabilitySetup
{
    private static readonly Action<ILogger, Exception?> LogMonitoringOpen = LoggerMessage.Define(
        LogLevel.Warning, new EventId(1, nameof(LogMonitoringOpen)), "Monitoring:AllowedNetworks está vacía: /health/ready y /metrics solo responden desde el propio servidor (loopback)");

    public static IServiceCollection AddMailObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<HealthOptions>(configuration.GetSection("Health"));
        services.Configure<MonitoringOptions>(configuration.GetSection("Monitoring"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MailMetrics>();
        services.AddScoped<QueueStats>();
        services.AddHostedService<QueueStatsRefresher>();
        services.AddSingleton<SmtpHealthCheck>();
        services.AddSingleton<FileServiceHealthCheck>();
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database")
            .AddCheck<SmtpHealthCheck>("smtp")
            .AddCheck<QueueHealthCheck>("queue")
            .AddCheck<StorageHealthCheck>("storage")
            .AddCheck<FileServiceHealthCheck>("fileservice");
        services.AddOpenTelemetry().WithMetrics(metrics => metrics
            .AddMeter(MailMetrics.MeterName)
            .AddAspNetCoreInstrumentation()
            .AddPrometheusExporter());
        return services;
    }

    public static WebApplication MapMailObservability(this WebApplication app)
    {
        // Anónimos pero con el límite global por IP (RateLimit:PerIpPerMinute): Uptime Kuma y Prometheus quedan muy por
        // debajo, y un flood anónimo no carga la BD (revisión de seguridad de ES-6).
        app.MapHealthChecks("/health/ready", new HealthCheckOptions { ResponseWriter = HealthResponseWriter.WriteAsync })
            .AllowAnonymous();
        app.MapPrometheusScrapingEndpoint("/metrics").AllowAnonymous();
        return app;
    }

    public static WebApplication UseMailMonitoringAccess(this WebApplication app)
    {
        var options = app.Services.GetRequiredService<IOptions<MonitoringOptions>>().Value;
        if (options.AllowedNetworks.Count == 0 && !app.Environment.IsDevelopment())
        {
            LogMonitoringOpen(app.Services.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ObservabilitySetup)), null);
        }

        app.UseMiddleware<MonitoringAccessMiddleware>();
        return app;
    }
}
