namespace Mail.Api.Http;

public static class ProblemDetailsSetup
{
    public static IServiceCollection AddMailProblemDetails(this IServiceCollection services)
    {
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
        {
            var problem = ctx.ProblemDetails;
            var status = problem.Status ?? ctx.HttpContext.Response.StatusCode;

            problem.Extensions.Remove("traceId");
            problem.Extensions["correlationId"] = ctx.HttpContext.GetCorrelationId();

            if (!problem.Extensions.TryGetValue("code", out var existing) || existing is null)
            {
                problem.Extensions["code"] = status switch
                {
                    400 => ErrorCodes.ValidationFailed,
                    401 => ErrorCodes.AuthInvalidKey,
                    403 => ErrorCodes.AuthForbidden,
                    404 => ErrorCodes.NotFound,
                    409 => ErrorCodes.InvalidState,
                    429 => ErrorCodes.RateLimited,
                    500 => ErrorCodes.InternalError,
                    _ => $"HTTP_{status}",
                };
            }

            problem.Type = $"https://csd/errors/{problem.Extensions["code"]}";

            if (status == 500)
            {
                problem.Title = "Error interno del servicio";
                problem.Detail = null;
            }
        });

        return services;
    }
}
