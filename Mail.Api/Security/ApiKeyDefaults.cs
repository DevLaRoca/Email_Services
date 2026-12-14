namespace Mail.Api.Security;

public static class ApiKeyDefaults
{
    public const string Scheme = "ApiKey";
    public const string HeaderName = "X-Api-Key";
    public const string SourceAppClaim = "source_app";
    public const string ApiClientIdClaim = "api_client_id";
    public const string PermissionClaim = "permission";
    public const string SendPolicy = "send";   // claim permission=send (CanSend)
    public const string AdminPolicy = "admin"; // claim permission=admin (CanAdmin)
}
