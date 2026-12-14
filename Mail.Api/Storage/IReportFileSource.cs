namespace Mail.Api.Storage;

public interface IReportFileSource
{
    /// Abre el archivo de un reporte generado. null si no existe o no pertenece a sourceApp (permanente).
    /// Lanza ReportSourceUnavailableException si el origen no responde (transitorio: se reintenta).
    /// El llamador libera ReportFile.Content.
    Task<ReportFile?> OpenAsync(string renderId, string sourceApp, CancellationToken ct);
}

public sealed record ReportFile(Stream Content, string ContentType);

public sealed class ReportSourceUnavailableException(string message, Exception? inner = null) : Exception(message, inner);
