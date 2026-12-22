namespace Mail.Api.Storage;

public interface IFileServiceClient
{
    /// GET /v1/files/{id}/access?app={app}. 200 → FileAccessInfo; otra respuesta → FileServiceException.
    Task<FileAccessInfo> CheckAccessAsync(Guid fileId, string app, string? correlationId, CancellationToken ct);

    /// GET /v1/files/{id}. 200 → stream de la respuesta (el llamador lo libera); otra → FileServiceException.
    Task<Stream> OpenReadAsync(Guid fileId, string? correlationId, CancellationToken ct);

    /// GET {BaseUrl}/health/ready, anónimo (sin X-Api-Key); false si no responde 2xx (503 = Unhealthy en File
    /// Service), timeout o BaseUrl vacía. No lanza.
    Task<bool> ProbeAsync(CancellationToken ct);
}

public sealed record FileAccessInfo(
    bool Allowed, string Status, string? FileName, string? ContentType, long Size, string? Sha256,
    DateTimeOffset? ExpiresAt, DateTimeOffset? CallerExpiresAt);

public enum FileServiceError { NotFound, Forbidden, Expired, InvalidRequest, Misconfigured, Unavailable }

public sealed class FileServiceException(FileServiceError error, int? httpStatus, string? code, string message, Exception? inner = null)
    : Exception(message, inner)
{
    public FileServiceError Error { get; } = error;
    public int? HttpStatus { get; } = httpStatus;
    public string? Code { get; } = code;
}
