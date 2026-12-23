using System.Collections.Concurrent;
using System.Diagnostics;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using Mail.Api.Observability;
using Mail.Api.Storage;
using Microsoft.Extensions.Options;

namespace Mail.Api.Sending;

/// Descarga los adjuntos de File Service de un lote a temporales verificados (sha256) y los borra al liberarse.
/// Un mismo fileId se descarga una sola vez por lote.
public sealed partial class FileServiceBatchCache(
    IFileServiceClient client,
    IOptions<FileServiceOptions> options,
    MailMetrics metrics,
    ILogger<FileServiceBatchCache> logger) : IAsyncDisposable
{
    /// Temporales más viejos que esto se consideran huérfanos (proceso caído antes de liberar el cache) y se borran
    /// al arrancar el worker. Holgado frente a DownloadTimeoutSeconds para no tocar descargas en curso de otra
    /// instancia que comparta la carpeta temporal.
    public static readonly TimeSpan StaleAge = TimeSpan.FromHours(1);

    public static string DirectoryPath { get; } = Path.Combine(Path.GetTempPath(), "mail-services-fs");

    private readonly Dictionary<Guid, string> files = [];

    // Carpeta alternativa (nombre único) por cada carpeta preferida que no resultó confiable.
    private static readonly ConcurrentDictionary<string, string> Fallbacks = new(StringComparer.OrdinalIgnoreCase);

    private string? directory;

    /// Prepara la carpeta de temporales y borra los huérfanos. Lo llama el worker al arrancar; los errores solo van
    /// al log (cada lote vuelve a comprobar la carpeta antes de descargar).
    public static void PrepareDirectory(ILogger logger) => PrepareDirectory(DirectoryPath, logger);

    internal static void PrepareDirectory(string preferred, ILogger logger)
    {
        try
        {
            EnsureDirectory(preferred, logger);

            // Incluye las carpetas alternativas de arranques anteriores. Nunca se borra dentro de una carpeta ajena.
            foreach (var candidate in Directory.EnumerateDirectories(Path.GetDirectoryName(preferred)!, Path.GetFileName(preferred) + "*"))
            {
                if (IsTrusted(candidate, logger))
                {
                    DeleteStale(candidate, logger);
                }
            }
        }
        catch (Exception ex) when (IsDirectoryError(ex))
        {
            LogPrepareFailed(logger, ex);
        }
    }

    /// Devuelve una carpeta que pertenece a la cuenta del servicio y a la que solo ella accede (Windows). Si la
    /// preferida es de otro usuario o un enlace (alguien la creó antes en un TEMP compartido), usa una de nombre único.
    internal static string EnsureDirectory(string preferred, ILogger logger)
    {
        Directory.CreateDirectory(preferred);
        if (IsTrusted(preferred, logger))
        {
            return preferred;
        }

        LogUntrustedDirectory(logger);
        var fallback = Fallbacks.GetOrAdd(preferred, static path => $"{path}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(fallback);
        return IsTrusted(fallback, logger) ? fallback : throw new IOException("No hay una carpeta de temporales segura para los adjuntos");
    }

    private static bool IsTrusted(string path, ILogger logger)
    {
        try
        {
            if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
            {
                return false;
            }

            return !OperatingSystem.IsWindows() || RestrictToServiceAccount(path);
        }
        catch (Exception ex) when (IsDirectoryError(ex))
        {
            LogPrepareFailed(logger, ex);
            return false;
        }
    }

    private static bool IsDirectoryError(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or PrivilegeNotHeldException or InvalidOperationException;

    private static void DeleteStale(string path, ILogger logger)
    {
        var limit = DateTime.UtcNow - StaleAge;
        foreach (var file in Directory.EnumerateFiles(path, "*.tmp"))
        {
            try
            {
                if (File.GetLastWriteTimeUtc(file) < limit)
                {
                    File.Delete(file);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogStaleDeleteFailed(logger, ex);
            }
        }
    }

    public async Task<string> GetAsync(Guid fileId, string expectedSha256, long? expectedSize, string? correlationId, CancellationToken ct)
    {
        if (files.TryGetValue(fileId, out var cached))
        {
            return cached;
        }

        try
        {
            directory ??= EnsureDirectory(DirectoryPath, logger);
        }
        catch (Exception ex) when (IsDirectoryError(ex))
        {
            // Problema del servidor, no del correo: se reintenta.
            var unavailable = new FileServiceException(FileServiceError.Unavailable, null, null, "No se pudo preparar la carpeta de temporales de adjuntos", ex);
            metrics.AttachmentFetchError(ErrorCode(unavailable));
            throw unavailable;
        }

        var path = Path.Combine(directory, $"{Guid.NewGuid():N}.tmp");
        var stopwatch = Stopwatch.StartNew();

        // DownloadTimeoutSeconds cubre toda la descarga (headers y cuerpo): una descarga detenida a la mitad no
        // bloquea el lote.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Max(1, options.Value.DownloadTimeoutSeconds)));
        try
        {
            using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            await using (var source = await client.OpenReadAsync(fileId, correlationId, timeout.Token).ConfigureAwait(false))
            await using (var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
            {
                var buffer = new byte[81920];
                long total = 0;
                while (true)
                {
                    int read;
                    try
                    {
                        read = await source.ReadAsync(buffer, timeout.Token).ConfigureAwait(false);
                    }
                    catch (Exception ex) when (ex is HttpRequestException or IOException)
                    {
                        throw new FileServiceException(FileServiceError.Unavailable, null, null, "Se cortó la descarga desde File Service", ex);
                    }

                    if (read == 0)
                    {
                        break;
                    }

                    // Corta antes de escribir: una respuesta más grande que lo validado no llena el disco.
                    total += read;
                    if (total > expectedSize)
                    {
                        throw new AttachmentCorruptException("El archivo descargado supera el tamaño validado al aceptar el correo");
                    }

                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), timeout.Token).ConfigureAwait(false);
                }
            }

            if (!string.Equals(Convert.ToHexStringLower(hash.GetHashAndReset()), expectedSha256, StringComparison.Ordinal))
            {
                throw new AttachmentCorruptException("El sha256 del archivo descargado no coincide con el validado al aceptar el correo");
            }

            stopwatch.Stop();
            metrics.AttachmentFetch(stopwatch.Elapsed.TotalSeconds);
            files[fileId] = path;
            return path;
        }
        catch (OperationCanceledException ex) when (!ct.IsCancellationRequested)
        {
            TryDelete(path);
            var unavailable = new FileServiceException(FileServiceError.Unavailable, null, null, "La descarga desde File Service superó el tiempo de espera", ex);
            metrics.AttachmentFetchError(ErrorCode(unavailable));
            throw unavailable;
        }
        catch (Exception ex)
        {
            TryDelete(path);
            if (ex is not OperationCanceledException)
            {
                metrics.AttachmentFetchError(ErrorCode(ex));
            }

            throw;
        }
    }

    public ValueTask DisposeAsync()
    {
        foreach (var path in files.Values)
        {
            TryDelete(path);
        }

        files.Clear();
        return ValueTask.CompletedTask;
    }

    private static string ErrorCode(Exception ex) => SmtpErrorClassifier.Classify(ex).Code;

    /// Sin herencia: control total solo para el usuario del proceso, SYSTEM y Administradores. false si el dueño es
    /// otro: un dueño ajeno puede volver a darse permisos aunque se cambie la ACL.
    [SupportedOSPlatform("windows")]
    private static bool RestrictToServiceAccount(string path)
    {
        const InheritanceFlags Inherit = InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit;
        var security = new DirectorySecurity();
        security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
        using var identity = WindowsIdentity.GetCurrent();
        var sids = new List<SecurityIdentifier>
        {
            new(WellKnownSidType.LocalSystemSid, null),
            new(WellKnownSidType.BuiltinAdministratorsSid, null),
        };
        if (identity.User is { } user)
        {
            sids.Add(user);
        }

        var info = new DirectoryInfo(path);
        if (info.GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is not SecurityIdentifier owner
            || !sids.Contains(owner))
        {
            return false;
        }

        foreach (var sid in sids)
        {
            security.AddAccessRule(new FileSystemAccessRule(sid, FileSystemRights.FullControl, Inherit, PropagationFlags.None, AccessControlType.Allow));
        }

        info.SetAccessControl(security);
        return true;
    }

    private void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(logger, ex);
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo borrar un temporal de adjunto")]
    private static partial void LogDeleteFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo preparar la carpeta de temporales de adjuntos")]
    private static partial void LogPrepareFailed(ILogger logger, Exception ex);

    [LoggerMessage(Level = LogLevel.Warning, Message = "La carpeta de temporales de adjuntos no es de la cuenta del servicio; se usa una de nombre único")]
    private static partial void LogUntrustedDirectory(ILogger logger);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo borrar un temporal huérfano de adjunto")]
    private static partial void LogStaleDeleteFailed(ILogger logger, Exception ex);
}
