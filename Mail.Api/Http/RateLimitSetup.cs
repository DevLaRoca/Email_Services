using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;

namespace Mail.Api.Http;

public static class RateLimitSetup
{
    public static IServiceCollection AddMailRateLimit(this IServiceCollection services, IConfiguration configuration)
    {
        var perMinute = configuration.GetValue<int?>("RateLimit:PerIpPerMinute") ?? 600;
        services.AddRateLimiter(o =>
        {
            o.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            o.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                perMinute <= 0
                    ? RateLimitPartition.GetNoLimiter("sin-limite")
                    : RateLimitPartition.GetFixedWindowLimiter(
                        context.Connection.RemoteIpAddress?.ToString() ?? "unknown",
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = perMinute,
                            Window = TimeSpan.FromMinutes(1),
                            QueueLimit = 0,
                        }));
            o.OnRejected = async (context, _) =>
            {
                var http = context.HttpContext;
                http.Response.StatusCode = StatusCodes.Status429TooManyRequests;
                http.Response.Headers.RetryAfter = "60";
                var problem = new ProblemDetails { Status = StatusCodes.Status429TooManyRequests, Title = "Demasiadas solicitudes" };
                problem.Extensions["code"] = ErrorCodes.RateLimited;
                await http.RequestServices.GetRequiredService<IProblemDetailsService>()
                    .WriteAsync(new ProblemDetailsContext { HttpContext = http, ProblemDetails = problem })
                    .ConfigureAwait(false);
            };
        });

        return services;
    }
}
