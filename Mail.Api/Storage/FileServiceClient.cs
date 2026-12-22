using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace Mail.Api.Storage;

public sealed partial class FileServiceClient : IFileServiceClient
{
    private const string ForbiddenCode = "FILE_FORBIDDEN";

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
        using var response = await SendAsync(path, correlationId, timeout.Token, ct).ConfigureAwait(false);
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
        var response = await SendAsync($"v1/files/{fileId:D}", correlationId, timeout.Token, ct).ConfigureAwait(false);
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

    public async Task<bool> ProbeAsync(CancellationToken ct)
    {
        if (!TryBase(out var baseUri))
        {
            return false;
        }

        using var timeout = StartTimeout(options.Value.AccessTimeoutSeconds, ct);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, "health/ready"));
            using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token).ConfigureAwait(false);
            return response.IsSuccessStatusCode;
        }
        catch (Exception ex) when (ex is HttpRequestException or OperationCanceledException)
        {
            LogProbeFailed(logger, ex);
            return false;
        }
    }

    private static CancellationTokenSource StartTimeout(int seconds, CancellationToken ct)
    {
        var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, seconds)));
        return timeout;
    }

    /// timeout: token enlazado con el límite de la llamada; ct: el del llamador, para distinguir su cancelación.
    private async Task<HttpResponseMessage> SendAsync(string pathAndQuery, string? correlationId, CancellationToken timeout, CancellationToken ct)
    {
        if (!TryBase(out var baseUri))
        {
            LogMisconfigured(logger, "FileService:BaseUrl vacía");
            throw new FileServiceException(FileServiceError.Misconfigured, null, null, "FileService:BaseUrl sin configurar");
        }

        using var request = new HttpRequestMessage(HttpMethod.Get, new Uri(baseUri, pathAndQuery));
        request.Headers.TryAddWithoutValidation("X-Api-Key", options.Value.ApiKey);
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
            throw await MapErrorAsync(response, timeout, ct).ConfigureAwait(false);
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
                return new FileServiceException(FileServiceError.Misconfigured, status, code, "File Service rechazó las credenciales de csd-mail");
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

    [LoggerMessage(Level = LogLevel.Error, Message = "File Service mal configurado en csd-mail: {Detail}")]
    private static partial void LogMisconfigured(ILogger logger, string detail);

    [LoggerMessage(Level = LogLevel.Warning, Message = "El sondeo de File Service falló")]
    private static partial void LogProbeFailed(ILogger logger, Exception ex);
}
