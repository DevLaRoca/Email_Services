using Microsoft.AspNetCore.Builder;
using Microsoft.Extensions.FileProviders;

namespace Mail.Api.Http;

public sealed class DocsSiteOptions
{
    /// <summary>Carpeta del sitio compilado. Vacío = "docs-site" junto al ejecutable (AppContext.BaseDirectory).</summary>
    public string Path { get; set; } = "";
}

public static partial class DocsSiteSetup
{
    /// <summary>
    /// Sirve el sitio estático en /docs/. Si la carpeta no existe no registra nada (log Information
    /// "Documentación no publicada: no existe {Path}") y /docs responde 404 como cualquier ruta desconocida.
    /// </summary>
    public static WebApplication UseMailDocsSite(this WebApplication app)
    {
        var options = app.Configuration.GetSection("Docs").Get<DocsSiteOptions>() ?? new();
        var configured = string.IsNullOrWhiteSpace(options.Path) ? "docs-site" : options.Path;
        var path = System.IO.Path.GetFullPath(configured, AppContext.BaseDirectory);

        if (!Directory.Exists(path))
        {
            LogNotPublished(app.Logger, path);
            UseDocs404(app);
            return app;
        }

        var provider = new PhysicalFileProvider(path);
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.Equals("/docs", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status301MovedPermanently;
                context.Response.Headers.Location = "/docs/" + context.Request.QueryString;
                return;
            }

            await next();
        });
        app.UseDefaultFiles(new DefaultFilesOptions { FileProvider = provider, RequestPath = "/docs" });
        app.UseStaticFiles(new StaticFileOptions { FileProvider = provider, RequestPath = "/docs" });
        UseDocs404(app);
        return app;
    }

    // Todo pedido bajo /docs que no atendieron los archivos estáticos responde 404 sin pasar por autenticación.
    private static void UseDocs404(WebApplication app) =>
        app.Use(async (context, next) =>
        {
            if (context.Request.Path.StartsWithSegments("/docs", StringComparison.OrdinalIgnoreCase))
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next();
        });

    [LoggerMessage(Level = LogLevel.Information, Message = "Documentación no publicada: no existe {Path}")]
    private static partial void LogNotPublished(ILogger logger, string path);
}
