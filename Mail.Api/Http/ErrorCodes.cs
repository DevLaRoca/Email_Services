namespace Mail.Api.Http;

public static class ErrorCodes
{
    public const string AuthInvalidKey   = "AUTH_INVALID_KEY";   // 401: falta, no existe, inactiva o vencida
    public const string AuthForbidden    = "AUTH_FORBIDDEN";     // 403: key válida sin el permiso
    public const string NotFound         = "NOT_FOUND";          // 404
    public const string ValidationFailed = "VALIDATION_FAILED";  // 400 genérico de model binding
    public const string InternalError    = "INTERNAL_ERROR";     // 500
}
