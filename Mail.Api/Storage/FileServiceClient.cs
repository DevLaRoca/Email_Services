using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Mail.Api.Storage;

public sealed partial class FileServiceClient : IFileServiceClient
{
    private const string ForbiddenCode = "FILE_FORBIDDEN";

    // App propia de la key de mail-services en File Service: solo se usa en el probe de la key.
    private const string ProbeApp = "mail-service";

    private static readonly JsonSerializerOptions MetadataJson = new(JsonSerializerDefaults.Web);

    private readonly HttpClient http;
    private readonly IOptions<FileServiceOptions> options;
    private readonly ILogger<FileServiceClient> logger;

    public FileServiceClient(HttpClient http, IOptions<FileServiceOptions> options, ILogger<FileServiceClient> logger)
    {
        this.http = http;
        this.options = options;
        this.logger = logger;
        this.http.Timeout = Timeout.InfiniteTimeSpan;
    }

    public async Task<FileAccessInfo> CheckAccessAsync(Guid fileId, string app, string? correlationId, CancellationToken ct)
    {
        var path = $"v1/files/{fileId:D}/access?app={Uri.EscapeDataString(app)}";

        // El mismo límite cubre headers y cuerpo: si File Service se detiene tras los headers, el POST del consumidor
        // recibe 503 en lugar de quedar colgado.
        using var timeout = StartTimeout(options.Value.AccessTimeoutSeconds, ct);
        using var response = await SendAsync(HttpMethod.Get, path, null, correlationId, null, MapErrorAsync, timeout.Token, ct).ConfigureAwait(false);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);
            return ParseAccess(document.RootElement);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new FileServiceException(FileServiceError.Unavailable, (int)response.StatusCode, null, "File Service superó el tiempo de espera", ex);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or HttpRequestException or IOException)
        {
            throw new FileServiceException(FileServiceError.Unavailable, (int)response.StatusCode, null, "Respuesta de File Service ilegible", ex);
        }
    }

    public async Task<Stream> OpenReadAsync(Guid fileId, string? correlationId, CancellationToken ct)
    {
        // Aquí el límite cubre hasta los headers (y el cuerpo de un error); el del contenido lo aplica quien lee el stream.
        using var timeout = StartTimeout(options.Value.DownloadTimeoutSeconds, ct);
        var response = await SendAsync(HttpMethod.Get, $"v1/files/{fileId:D}", null, correlationId, null, MapErrorAsync, timeout.Token, ct).ConfigureAwait(false);
        try
        {
            return await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    public async Task<FileUploadResult> UploadAsync(FileUploadRequest request, CancellationToken ct)
    {
        var metadata = JsonSerializer.Serialize(new
        {
            fileName = request.FileName,
            contentType = request.ContentType,
            retention = "standard",
            // File Service rechaza claves de tag en camelCase ("sourceApp" → VALIDATION_FAILED); la app de origen ya
            // va en la Idempotency-Key y en el correo.
            tags = new { source = "mail-service" },
            expectedSha256 = request.Sha256,
        }, MetadataJson);

        using var content = new MultipartFormDataContent();
        content.Add(new StringContent(metadata, System.Text.Encoding.UTF8, "application/json"), "metadata");
        var file = new ReadOnlyMemoryContent(request.Content);
        file.Headers.ContentType = MediaTypeHeaderValue.TryParse(request.ContentType, out var type) ? type : new MediaTypeHeaderValue("application/octet-stream");
        content.Add(file, "file", request.FileName);

        // El mismo límite cubre el envío y la lectura del cuerpo de la respuesta.
        using var timeout = StartTimeout(options.Value.UploadTimeoutSeconds, ct);
        using var response = await SendAsync(HttpMethod.Post, "v1/files", content, request.CorrelationId, request.IdempotencyKey, MapUploadErrorAsync, timeout.Token, ct).ConfigureAwait(false);
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(timeout.Token).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout.Token).ConfigureAwait(false);
            return ParseUpload(document.RootElement, response.StatusCode == HttpStatusCode.Created);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new FileServiceException(FileServiceError.Unavailable, (int)response.StatusCode, null, "File Service superó el tiempo de espera", ex);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException or HttpRequestException or IOException)
        {
            throw new FileServiceException(FileServiceError.Unavailable, (int)response.StatusCode, null, "Respuesta de File Service ilegible", ex);
        }
    }

    public async Task<FileServiceProbe> ProbeAsync(CancellationToken ct)
    {
        if (!TryBase(out var baseUri))
        {
            return FileServiceProbe.Unavailable;
        }

        using (var timeout = StartTimeout(options.Value.AccessTimeoutSeconds, ct))
        {
            try
            {
                using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "health/ready"));
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
                if (!response.IsSuccessStatusCode)
                {
                    return FileServiceProbe.Unavailable;
                }
            }
            catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
            {
                LogProbeFailed(logger, ex);
                return FileServiceProbe.Unavailable;
            }
        }

        // La key: acceso a un archivo que no existe. File Service autentica antes de buscarlo, así que una key
        // aceptada responde 404 (o 400/403 del archivo); solo 401 y 403 AUTH_SCOPE_MISSING son problemas de la key.
        try
        {
            await CheckAccessAsync(Guid.Empty, ProbeApp, null, ct).ConfigureAwait(false);
            return FileServiceProbe.Healthy;
        }
        catch (FileServiceException ex)
        {
            return ex switch
            {
                { Error: FileServiceError.Misconfigured, HttpStatus: 401 } => FileServiceProbe.KeyRejected,
                { Error: FileServiceError.Misconfigured, HttpStatus: 403 } => FileServiceProbe.ScopeMissing,
                { Error: FileServiceError.Unavailable or FileServiceError.Misconfigured } => FileServiceProbe.Unavailable,
                _ => FileServiceProbe.Healthy,
            };
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            return FileServiceProbe.Unavailable;
        }
    }

    private static CancellationTokenSource StartTimeout(int seconds, CancellationToken ct)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        return timeout;
    }

    private delegate Task<FileServiceException> ErrorMapper(HttpResponseMessage response, CancellationToken timeout, CancellationToken ct);

    /// timeout: token enlazado con el límite de la llamada; ct: el del llamador, para distinguir su cancelación.
    private async Task<HttpResponseMessage> SendAsync(
        HttpMethod method, string pathAndQuery, HttpContent? content, string? correlationId, string? idempotencyKey,
        ErrorMapper mapError, CancellationToken timeout, CancellationToken ct)
    {
        if (!TryBase(out var baseUri))
        {
            LogMisconfigured(logger, "FileService:BaseUrl vacía");
            throw new FileServiceException(FileServiceError.Misconfigured, null, null, "FileService:BaseUrl sin configurar");
        }

        using var request = new HttpRequestMessage(method, new Uri(baseUri, pathAndQuery)) { Content = content };
        request.Headers.TryAddWithoutValidation("X-Api-Key", options.Value.ApiKey);
        if (!string.IsNullOrEmpty(idempotencyKey))
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (!string.IsNullOrEmpty(correlationId))
        {
            request.Headers.TryAddWithoutValidation("X-Correlation-Id", correlationId);
        }

        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout).ConfigureAwait(false);
        }
        catch (HttpRequestException ex)
        {
            throw new FileServiceException(FileServiceError.Unavailable, null, null, "File Service no responde", ex);
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            throw new FileServiceException(FileServiceError.Unavailable, null, null, "File Service superó el tiempo de espera", ex);
        }

        if (response.IsSuccessStatusCode)
        {
            return response;
        }

        try
        {
            throw await mapError(response, timeout, ct).ConfigureAwait(false);
        }
        finally
        {
            response.Dispose();
        }
    }

    private async Task<FileServiceException> MapErrorAsync(HttpResponseMessage response, CancellationToken timeout, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var code = await ReadCodeAsync(response, timeout, ct).ConfigureAwait(false);
        switch (response.StatusCode)
        {
            case HttpStatusCode.NotFound:
                return new FileServiceException(FileServiceError.NotFound, status, code, "Archivo no encontrado en File Service");
            case HttpStatusCode.Gone:
                return new FileServiceException(FileServiceError.Expired, status, code, "Archivo vencido en File Service");
            case HttpStatusCode.Forbidden when code == ForbiddenCode:
                return new FileServiceException(FileServiceError.Forbidden, status, code, "File Service niega el acceso al archivo");
            case HttpStatusCode.Forbidden or HttpStatusCode.Unauthorized:
                LogMisconfigured(logger, $"HTTP {status} {code}");
                return new FileServiceException(FileServiceError.Misconfigured, status, code, "File Service rechazó las credenciales de mail-services");
            case HttpStatusCode.BadRequest:
                return new FileServiceException(FileServiceError.InvalidRequest, status, code, "File Service rechazó la solicitud");
            case HttpStatusCode.TooManyRequests:
                return new FileServiceException(FileServiceError.Unavailable, status, code, "File Service limitó la solicitud");
            default:
                if (status >= 500)
                {
                    return new FileServiceException(FileServiceError.Unavailable, status, code, $"File Service respondió {status}");
                }

                LogMisconfigured(logger, $"HTTP {status} {code}");
                return new FileServiceException(FileServiceError.Misconfigured, status, code, $"File Service respondió {status}");
        }
    }

    private async Task<FileServiceException> MapUploadErrorAsync(HttpResponseMessage response, CancellationToken timeout, CancellationToken ct)
    {
        var status = (int)response.StatusCode;
        var (code, detail) = await ReadErrorAsync(response, timeout, ct).ConfigureAwait(false);
        var error = MapUpload(response.StatusCode, status, code, detail);
        return new FileServiceException(error.Error, error.HttpStatus, error.Code, error.Message) { Detail = detail };
    }

    private FileServiceException MapUpload(HttpStatusCode statusCode, int status, string? code, string? detail)
    {
        switch (statusCode)
        {
            case HttpStatusCode.BadRequest when code is "IDEMPOTENCY_KEY_REQUIRED" or "METADATA_MUST_PRECEDE_FILE" or "RETENTION_INVALID":
                LogMisconfigured(logger, $"HTTP {status} {code} {detail}".TrimEnd());
                return new FileServiceException(FileServiceError.Misconfigured, status, code, "File Service rechazó la subida por un error de mail-services");
            case HttpStatusCode.BadRequest:
                return new FileServiceException(FileServiceError.Rejected, status, code, "File Service rechazó el archivo");
            case HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden:
                LogMisconfigured(logger, $"HTTP {status} {code} {detail}".TrimEnd());
                return new FileServiceException(FileServiceError.Misconfigured, status, code, "File Service rechazó las credenciales de mail-services");
            case HttpStatusCode.Conflict when code == "IDEMPOTENCY_IN_PROGRESS":
                return new FileServiceException(FileServiceError.Unavailable, status, code, "File Service tiene la misma subida en curso");
            case HttpStatusCode.Conflict:
                LogMisconfigured(logger, $"HTTP {status} {code} {detail}".TrimEnd());
                return new FileServiceException(FileServiceError.Misconfigured, status, code, "File Service reportó un conflicto de idempotencia");
            case HttpStatusCode.RequestEntityTooLarge:
                return new FileServiceException(FileServiceError.TooLarge, status, code, "File Service rechazó el archivo por tamaño");
            case HttpStatusCode.UnsupportedMediaType:
                return new FileServiceException(FileServiceError.Rejected, status, code, "File Service rechazó el tipo de archivo");
            case HttpStatusCode.UnprocessableEntity when code == "FILE_INFECTED":
                return new FileServiceException(FileServiceError.Rejected, status, code, "File Service rechazó el archivo");
            case HttpStatusCode.UnprocessableEntity:
                return new FileServiceException(FileServiceError.Unavailable, status, code, "File Service detectó el contenido alterado");
            case HttpStatusCode.TooManyRequests:
                return new FileServiceException(FileServiceError.Unavailable, status, code, "File Service limitó la solicitud");
            default:
                if (status >= 500)
                {
                    return new FileServiceException(FileServiceError.Unavailable, status, code, $"File Service respondió {status}");
                }

                LogMisconfigured(logger, $"HTTP {status} {code} {detail}".TrimEnd());
                return new FileServiceException(FileServiceError.Misconfigured, status, code, $"File Service respondió {status}");
        }
    }

    private const int MaxDetailLength = 500;

    /// code y `errors` (JSON crudo, recortado) del problem+json de File Service; null si no se pueden leer.
    private static async Task<(string? Code, string? Detail)> ReadErrorAsync(HttpResponseMessage response, CancellationToken timeout, CancellationToken ct)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(timeout).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout).ConfigureAwait(false);
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return (null, null);
            }

            var code = root.TryGetProperty("code", out var c) && c.ValueKind == JsonValueKind.String ? c.GetString() : null;
            string? detail = null;
            if (root.TryGetProperty("errors", out var errors) && errors.ValueKind == JsonValueKind.Object)
            {
                detail = errors.GetRawText();
            }
            else if (root.TryGetProperty("detail", out var d) && d.ValueKind == JsonValueKind.String)
            {
                detail = d.GetString();
            }

            return (code, detail is { Length: > MaxDetailLength } ? detail[..MaxDetailLength] : detail);
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return (null, null);
        }
    }

    private static async Task<string?> ReadCodeAsync(HttpResponseMessage response, CancellationToken timeout, CancellationToken ct)
    {
        try
        {
            await using var body = await response.Content.ReadAsStreamAsync(timeout).ConfigureAwait(false);
            using var document = await JsonDocument.ParseAsync(body, cancellationToken: timeout).ConfigureAwait(false);
            return document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                    ? code.GetString()
                    : null;
        }
        catch (Exception ex) when (ex is JsonException or HttpRequestException or IOException || (ex is OperationCanceledException && !ct.IsCancellationRequested))
        {
            return null;
        }
    }

    private static FileUploadResult ParseUpload(JsonElement root, bool created)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("fileId", out var id) || id.ValueKind != JsonValueKind.String)
        {
            throw new JsonException("Respuesta inesperada");
        }

        return new FileUploadResult(
            id.GetGuid(),
            root.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0,
            Text(root, "sha256")?.ToLowerInvariant() ?? "",
            Date(root, "expiresAt"),
            created);
    }

    private static FileAccessInfo ParseAccess(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException("Respuesta inesperada");
        }

        DateTimeOffset? callerExpires = null;
        if (root.TryGetProperty("caller", out var caller) && caller.ValueKind == JsonValueKind.Object)
        {
            callerExpires = Date(caller, "expiresAt");
        }

        return new FileAccessInfo(
            root.TryGetProperty("allowed", out var allowed) && allowed.ValueKind == JsonValueKind.True,
            Text(root, "status") ?? "",
            Text(root, "fileName"),
            Text(root, "contentType"),
            root.TryGetProperty("size", out var size) && size.ValueKind == JsonValueKind.Number ? size.GetInt64() : 0,
            Text(root, "sha256")?.ToLowerInvariant(),
            Date(root, "expiresAt"),
            callerExpires);
    }

    private static string? Text(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static DateTimeOffset? Date(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value) && value.ValueKind == JsonValueKind.String ? value.GetDateTimeOffset() : null;

    private bool TryBase(out Uri baseUri)
    {
        // Con barra final y rutas relativas sin barra inicial, un BaseUrl con ruta (http://host/fileservice) la conserva.
        var value = options.Value.BaseUrl;
        if (!string.IsNullOrWhiteSpace(value) && !value.EndsWith('/'))
        {
            value += "/";
        }

        if (Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "http" or "https")
        {
            baseUri = uri;
            return true;
        }

        baseUri = null!;
        return false;
    }

    [LoggerMessage(Level = LogLevel.Error, Message = "File Service mal configurado en mail-services: {Detail}")]
    private static partial void LogMisconfigured(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "El sondeo de File Service falló")]
    private static partial void LogProbeFailed(ILogger logger, Exception ex);
}
