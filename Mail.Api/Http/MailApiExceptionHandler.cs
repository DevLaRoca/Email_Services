using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;

namespace Mail.Api.Http;

public sealed partial class MailApiExceptionHandler(IProblemDetailsService problemDetails, ILogger<MailApiExceptionHandler> logger) : IExceptionHandler
{
    public async ValueTask<bool> TryHandleAsync(HttpContext httpContext, Exception exception, CancellationToken cancellationToken)
    {
        if (exception is not MailApiException api)
        {
            return false;
        }

        LogHandled(logger, api.Code);
        httpContext.Response.StatusCode = api.Status;
        if (api.RetryAfter is { } retryAfter)
        {
            httpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        var problem = new ProblemDetails { Status = api.Status, Title = api.Title };
        problem.Extensions["code"] = api.Code;
        if (api.Extensions is not null)
        {
            foreach (var (key, value) in api.Extensions)
            {
                problem.Extensions[key] = value;
            }
        }

        await problemDetails.WriteAsync(new ProblemDetailsContext { HttpContext = httpContext, ProblemDetails = problem }).ConfigureAwait(false);
        return true;
    }

    [LoggerMessage(Level = LogLevel.Debug, Message = "Respuesta de error esperada {Code}")]
    private static partial void LogHandled(ILogger logger, string code);
}
