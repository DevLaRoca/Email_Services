using System.Security.Claims;
using System.Text.Encodings.Web;
using Mail.Api.Http;
using Microsoft.AspNetCore.Authentication;
using Microsoft.Extensions.Options;

namespace Mail.Api.Security;

public sealed class ApiKeyAuthenticationHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options,
    ILoggerFactory logger,
    UrlEncoder encoder,
    IApiClientStore store,
    IProblemDetailsService problemDetails)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override async Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        var key = Request.Headers[ApiKeyDefaults.HeaderName].ToString();
        if (string.IsNullOrWhiteSpace(key))
        {
            return AuthenticateResult.NoResult();
        }

        var client = await store.FindActiveByKeyHashAsync(ApiKeyHasher.Hash(key), Context.RequestAborted);
        if (client is null)
        {
            return AuthenticateResult.Fail("Invalid API key");
        }

        var claims = new List<Claim>
        {
            new(ApiKeyDefaults.SourceAppClaim, client.SourceApp),
            new(ApiKeyDefaults.ApiClientIdClaim, client.ApiClientId.ToString(System.Globalization.CultureInfo.InvariantCulture)),
            new(ClaimTypes.Name, client.SourceApp),
        };
        if (client.CanSend)
        {
            claims.Add(new Claim(ApiKeyDefaults.PermissionClaim, "send"));
        }

        if (client.CanAdmin)
        {
            claims.Add(new Claim(ApiKeyDefaults.PermissionClaim, "admin"));
        }

        var identity = new ClaimsIdentity(claims, Scheme.Name);
        return AuthenticateResult.Success(new AuthenticationTicket(new ClaimsPrincipal(identity), Scheme.Name));
    }

    protected override Task HandleChallengeAsync(AuthenticationProperties properties) =>
        WriteProblemAsync(StatusCodes.Status401Unauthorized, ErrorCodes.AuthInvalidKey, "API key ausente o inválida");

    protected override Task HandleForbiddenAsync(AuthenticationProperties properties) =>
        WriteProblemAsync(StatusCodes.Status403Forbidden, ErrorCodes.AuthForbidden, "La API key no tiene permiso para esta operación");

    private async Task WriteProblemAsync(int status, string code, string title)
    {
        Response.StatusCode = status;
        var problem = new Microsoft.AspNetCore.Mvc.ProblemDetails { Status = status, Title = title };
        problem.Extensions["code"] = code;
        await problemDetails.WriteAsync(new ProblemDetailsContext { HttpContext = Context, ProblemDetails = problem });
    }
}
