using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace Mail.Api.Storage;

public sealed class ReportsOptions
{
    /// Carpeta del stub, con una subcarpeta por app: {StubPath}/{sourceApp}/{renderId}.pdf.
    /// Vacía → ningún reporte existe (todo renderId da ATTACHMENT_UNAVAILABLE).
    public string StubPath { get; set; } = "";
}

public sealed partial class FolderReportFileSource(IOptions<ReportsOptions> options) : IReportFileSource
{
    [GeneratedRegex(@"^[A-Za-z0-9_-]{1,100}\z")]
    private static partial Regex ValidSegment();

    public Task<ReportFile?> OpenAsync(string renderId, string sourceApp, CancellationToken ct)
    {
        var stubPath = options.Value.StubPath;
        // La subcarpeta por app hace que una app solo vea sus reportes, como lo hará csd-reports.
        if (string.IsNullOrWhiteSpace(stubPath) || !ValidSegment().IsMatch(renderId) || !ValidSegment().IsMatch(sourceApp))
        {
            return Task.FromResult<ReportFile?>(null);
        }

        var root = Path.GetFullPath(stubPath);
        var rootWithSeparator = root.EndsWith(Path.DirectorySeparatorChar) ? root : root + Path.DirectorySeparatorChar;
        var path = Path.GetFullPath(Path.Combine(root, sourceApp, renderId + ".pdf"));
        if (!path.StartsWith(rootWithSeparator, StringComparison.Ordinal) || !File.Exists(path))
        {
            return Task.FromResult<ReportFile?>(null);
        }

        return Task.FromResult<ReportFile?>(new ReportFile(File.OpenRead(path), "application/pdf"));
    }
}
