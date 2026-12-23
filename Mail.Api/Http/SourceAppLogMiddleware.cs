using Serilog;
using Serilog.Context;

namespace Mail.Api.Http;

public sealed class SourceAppLogMiddleware(RequestDelegate next)
{
    public async Task InvokeAsync(HttpContext context, IDiagnosticContext diagnosticContext)
    {
        // El handler de API key pone ClaimTypes.Name = SourceApp: así Http no depende de Security.
        var sourceApp = context.User.Identity?.IsAuthenticated == true
            ? context.User.Identity.Name
            : null;

        if (sourceApp is null)
        {
            await next(context);
            return;
        }

        diagnosticContext.Set("SourceApp", sourceApp);
        using (LogContext.PushProperty("SourceApp", sourceApp))
        {
            await next(context);
        }
    }
}
