using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Mail.Api.Retention;

public static class RetentionSetup
{
    public static IServiceCollection AddMailRetention(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RetentionOptions>(configuration.GetSection("Retention"));
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<RetentionJob>();
        services.AddHostedService<RetentionWorker>();
        return services;
    }
}
