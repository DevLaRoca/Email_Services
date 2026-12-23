using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authorization;

namespace Mail.Api.Security;

public static class SecuritySetup
{
    public static IServiceCollection AddMailApiKeyAuth(this IServiceCollection services)
    {
        // IApiClientStore se registra en Program.cs junto al DbContext: Security no depende de Data.
        services.AddMemoryCache();

        services.AddAuthentication(ApiKeyDefaults.Scheme)
            .AddScheme<AuthenticationSchemeOptions, ApiKeyAuthenticationHandler>(ApiKeyDefaults.Scheme, null);

        services.AddAuthorizationBuilder()
            .SetFallbackPolicy(new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build())
            .AddPolicy(ApiKeyDefaults.SendPolicy, p => p.RequireClaim(ApiKeyDefaults.PermissionClaim, "send"))
            .AddPolicy(ApiKeyDefaults.AdminPolicy, p => p.RequireClaim(ApiKeyDefaults.PermissionClaim, "admin"));

        return services;
    }
}
