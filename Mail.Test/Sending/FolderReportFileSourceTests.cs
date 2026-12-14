using Mail.Api.Storage;
using Microsoft.Extensions.Options;

namespace Mail.Test.Sending;

public sealed class FolderReportFileSourceTests : IDisposable
{
    private readonly string folder = Path.Combine(Path.GetTempPath(), "mail-reports-" + Guid.NewGuid().ToString("N"));

    public FolderReportFileSourceTests() => Directory.CreateDirectory(Path.Combine(folder, "app"));

    public void Dispose() => Directory.Delete(folder, true);

    private static FolderReportFileSource Source(string path) => new(Options.Create(new ReportsOptions { StubPath = path }));

    [Fact]
    public async Task StubPathVacio_DevuelveNull() =>
        Assert.Null(await Source("").OpenAsync("render-1", "app", TestContext.Current.CancellationToken));

    [Fact]
    public async Task ArchivoPresente_DevuelveContenido()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "app", "render-1.pdf"), "pdf", TestContext.Current.CancellationToken);

        var report = await Source(folder).OpenAsync("render-1", "app", TestContext.Current.CancellationToken);

        Assert.NotNull(report);
        await using var content = report.Content;
        using var reader = new StreamReader(content);
        Assert.Equal("pdf", await reader.ReadToEndAsync(TestContext.Current.CancellationToken));
        Assert.Equal("application/pdf", report.ContentType);
    }

    [Fact]
    public async Task ReporteDeOtraApp_DevuelveNull()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "app", "render-1.pdf"), "pdf", TestContext.Current.CancellationToken);

        Assert.Null(await Source(folder).OpenAsync("render-1", "otra-app", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task SourceAppConPuntosPuntos_DevuelveNull()
    {
        await File.WriteAllTextAsync(Path.Combine(folder, "render-1.pdf"), "pdf", TestContext.Current.CancellationToken);

        Assert.Null(await Source(folder).OpenAsync("render-1", "..", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Inexistente_DevuelveNull() =>
        Assert.Null(await Source(folder).OpenAsync("otro", "app", TestContext.Current.CancellationToken));

    [Fact]
    public async Task RenderIdConPuntosPuntos_DevuelveNull() =>
        Assert.Null(await Source(folder).OpenAsync("../render-1", "app", TestContext.Current.CancellationToken));
}
