using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.Extensions.DependencyInjection.Extensions;
using OpenTelemetry.Metrics;

namespace Mail.Api.Observability;

public static class ObservabilitySetup
{
    public static IServiceCollection AddMailObservability(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<HealthOptions>(configuration.GetSection("Health"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<MailMetrics>();
        services.AddScoped<QueueStats>();
        services.AddHostedService<QueueStatsRefresher>();
        services.AddSingleton<SmtpHealthCheck>();
        services.AddHealthChecks()
            .AddCheck<DatabaseHealthCheck>("database")
            .AddCheck<SmtpHealthCheck>("smtp")
            .AddCheck<QueueHealthCheck>("queue");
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
}
