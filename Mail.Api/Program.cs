using Mail.Api.Configuration;
using Mail.Api.Data;
using Mail.Api.Emails;
using Mail.Api.Http;
using Mail.Api.Logging;
using Mail.Api.Observability;
using Mail.Api.Retention;
using Mail.Api.Security;
using Mail.Api.Sending;
using Microsoft.AspNetCore.OpenApi;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.OpenApi;
using Scalar.AspNetCore;
using Serilog;

var builder = WebApplication.CreateBuilder(args);
builder.Configuration.AddDpapiSecrets();

builder.AddMailSerilog();
builder.Services.AddWindowsService(o => o.ServiceName = "mail-services");
builder.Services.AddControllers();
builder.Services.AddMailProblemDetails();
builder.Services.AddExceptionHandler<MailApiExceptionHandler>();
builder.Services.AddMailApiKeyAuth();
builder.Services.AddMailEmails(builder.Configuration);
builder.Services.AddMailSending(builder.Configuration);
builder.Services.AddMailRateLimit(builder.Configuration);
builder.Services.AddMailObservability(builder.Configuration);
builder.Services.AddMailRetention(builder.Configuration);
builder.Services.AddMailReverseProxy(builder.Configuration);
builder.Services.AddOpenApi(o => o.AddDocumentTransformer((document, _, _) =>
{
    document.Components ??= new OpenApiComponents();
    document.Components.SecuritySchemes ??= new Dictionary<string, IOpenApiSecurityScheme>();
    document.Components.SecuritySchemes[ApiKeyDefaults.Scheme] = new OpenApiSecurityScheme
    {
        Type = SecuritySchemeType.ApiKey,
        In = ParameterLocation.Header,
        Name = ApiKeyDefaults.HeaderName,
    };

    var requirement = new OpenApiSecurityRequirement
    {
        [new OpenApiSecuritySchemeReference(ApiKeyDefaults.Scheme, document)] = [],
    };
    foreach (var operation in document.Paths.Values.Where(p => p.Operations is not null).SelectMany(p => p.Operations!.Values))
    {
        operation.Security ??= [];
        operation.Security.Add(requirement);
    }

    return Task.CompletedTask;
}));

builder.Services.AddDbContext<MailDbContext>(o => o.UseSqlServer(builder.Configuration.GetConnectionString("Mail"), sql => sql.MigrationsHistoryTable("__EFMigrationsHistory", "mail")));
builder.Services.AddScoped<IApiClientStore, ApiClientStore>();

var app = builder.Build();

app.UseMailReverseProxy();
app.UseMiddleware<CorrelationIdMiddleware>();
app.UseMailMonitoringAccess();
app.UseSerilogRequestLogging();
app.UseExceptionHandler();
app.UseStatusCodePages();
app.UseMailDocsSite();
// Antes de autenticar: los pedidos con key inválida (401) también cuentan, así se frena un barrido de keys.
app.UseRateLimiter();
app.UseAuthentication();
app.UseMiddleware<SourceAppLogMiddleware>();
app.UseAuthorization();

// Contrato y Scalar anónimos solo en Development: en otros entornos (Staging, Production) no se exponen.
if (app.Environment.IsDevelopment())
{
    app.MapOpenApi().AllowAnonymous();
    var scalarKey = app.Configuration["Scalar:ApiKey"];
    app.MapScalarApiReference(o =>
    {
        o.WithTitle("mail-services v1");
        if (!string.IsNullOrWhiteSpace(scalarKey))
        {
            o.AddPreferredSecuritySchemes(ApiKeyDefaults.Scheme)
                .AddApiKeyAuthentication(ApiKeyDefaults.Scheme, k => k.Value = scalarKey);
        }
    }).AllowAnonymous();
}

app.MapControllers();

// Salud mínima: el proceso responde.
app.MapGet("/health/live", () => Results.Ok(new { status = "Healthy" })).AllowAnonymous().DisableRateLimiting();
app.MapMailObservability();

app.Run();

public partial class Program;
