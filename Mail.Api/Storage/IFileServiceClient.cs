namespace Mail.Api.Storage;

public interface IFileServiceClient
{
    /// GET /v1/files/{id}/access?app={app}. 200 → FileAccessInfo; otra respuesta → FileServiceException.
    Task<FileAccessInfo> CheckAccessAsync(Guid fileId, string app, string? correlationId, CancellationToken ct);

    /// GET /v1/files/{id}. 200 → stream de la respuesta (el llamador lo libera); otra → FileServiceException.
    Task<Stream> OpenReadAsync(Guid fileId, string? correlationId, CancellationToken ct);

    /// POST /v1/files (multipart: metadata, luego file). 201/200 → FileUploadResult; otra respuesta → FileServiceException.
    Task<FileUploadResult> UploadAsync(FileUploadRequest request, CancellationToken ct);

    /// Primero GET {BaseUrl}/health/ready, anónimo: si no responde 2xx (503 = Unhealthy en File Service), timeout o
    /// BaseUrl vacía → Unavailable. Después comprueba la key con GET /v1/files/{Guid.Empty}/access: el archivo no
    /// existe, así que una key aceptada da 404; 401 → KeyRejected; 403 AUTH_SCOPE_MISSING → ScopeMissing. No lanza.
    Task<FileServiceProbe> ProbeAsync(CancellationToken ct);
}

public sealed record FileAccessInfo(
    bool Allowed, string Status, string? FileName, string? ContentType, long Size, string? Sha256,
    DateTimeOffset? ExpiresAt, DateTimeOffset? CallerExpiresAt);

public sealed record FileUploadRequest(
    string FileName, string ContentType, ReadOnlyMemory<byte> Content, string Sha256,
    string IdempotencyKey, string SourceApp, string? CorrelationId);

public sealed record FileUploadResult(Guid FileId, long Size, string Sha256, DateTimeOffset? ExpiresAt, bool Created);

public enum FileServiceProbe { Healthy, Unavailable, KeyRejected, ScopeMissing }

public enum FileServiceError { NotFound, Forbidden, Expired, InvalidRequest, Misconfigured, Unavailable, TooLarge, Rejected }

public sealed class FileServiceException(FileServiceError error, int? httpStatus, string? code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public FileServiceError Error { get; } = error;
    public int? HttpStatus { get; } = httpStatus;
    public string? Code { get; } = code;

    /// Detalle de validación que devolvió File Service (`errors` del problem+json, recortado). Solo para el log.
    public string? Detail { get; init; }
}
