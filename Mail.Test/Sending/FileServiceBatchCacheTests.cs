using Mail.Api.Observability;
using Mail.Api.Sending;
using Mail.Api.Storage;
using Mail.Test.Storage;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace Mail.Test.Sending;

public sealed class FileServiceBatchCacheTests : IDisposable
{
    private readonly FakeFileServiceClient fileService = new();
    private readonly FakeMeterFactory meters = new();

    public void Dispose() => meters.Dispose();

    private FileServiceBatchCache NewCache(int downloadTimeoutSeconds = 60) => new(
        fileService, Options.Create(new FileServiceOptions { DownloadTimeoutSeconds = downloadTimeoutSeconds }),
        new MailMetrics(meters), NullLogger<FileServiceBatchCache>.Instance);

    [Fact]
    public async Task HashIgual_DevuelveTemporalConElContenido_YLoBorraAlLiberar()
    {
        var content = new byte[] { 1, 2, 3, 4 };
        var id = fileService.AddFile(content);
        var cache = NewCache();

        var path = await cache.GetAsync(id, FakeFileServiceClient.Sha256Of(content), content.Length, "c", TestContext.Current.CancellationToken);

        Assert.Equal(content, await File.ReadAllBytesAsync(path, TestContext.Current.CancellationToken));
        await cache.DisposeAsync();
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task MismoFileId_SeDescargaUnaVez_YDevuelveLaMismaRuta()
    {
        var content = new byte[] { 9, 8, 7 };
        var id = fileService.AddFile(content);
        await using var cache = NewCache();

        var first = await cache.GetAsync(id, FakeFileServiceClient.Sha256Of(content), content.Length, null, TestContext.Current.CancellationToken);
        var second = await cache.GetAsync(id, FakeFileServiceClient.Sha256Of(content), content.Length, null, TestContext.Current.CancellationToken);

        Assert.Equal(first, second);
        Assert.Single(fileService.OpenCalls);
    }

    [Fact]
    public async Task HashDistinto_Lanza_YNoDejaTemporal()
    {
        // Tamaño al azar: identifica el temporal de esta prueba aunque otro proceso use la misma carpeta.
        var content = new byte[Random.Shared.Next(10_000, 1_000_000)];
        var id = fileService.AddFile(content);
        var started = DateTime.UtcNow.AddSeconds(-1);
        await using var cache = NewCache();

        await Assert.ThrowsAsync<AttachmentCorruptException>(
            () => cache.GetAsync(id, new string('0', 64), null, null, TestContext.Current.CancellationToken));

        var directory = Path.Combine(Path.GetTempPath(), "mail-services-fs");
        var leftovers = Directory.Exists(directory)
            ? Directory.GetFiles(directory).Where(f => new FileInfo(f).Length == content.Length && File.GetLastWriteTimeUtc(f) >= started)
            : [];
        Assert.Empty(leftovers);
    }

    [Fact]
    public async Task ContenidoMayorAlValidado_CortaLaDescarga()
    {
        var content = new byte[1_000_000];
        var id = fileService.AddFile(content);
        var source = new MemoryStream(content);
        long readBeforeClose = 0;
        fileService.OpenStreams[id] = () => new ObservedStream(source, position => readBeforeClose = position);
        await using var cache = NewCache();

        // El sha256 es el correcto: lo que corta es el tamaño.
        await Assert.ThrowsAsync<AttachmentCorruptException>(
            () => cache.GetAsync(id, FakeFileServiceClient.Sha256Of(content), 1000, null, TestContext.Current.CancellationToken));

        Assert.InRange(readBeforeClose, 1, 81920);
    }

    private sealed class ObservedStream(MemoryStream inner, Action<long> onDispose) : MemoryStream
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) => inner.ReadAsync(buffer, cancellationToken);

        protected override void Dispose(bool disposing)
        {
            onDispose(inner.Position);
            base.Dispose(disposing);
        }
    }

    [Fact]
    public async Task ErrorDeFileService_SeRelanza()
    {
        var id = Guid.NewGuid();
        fileService.OpenErrors[id] = new FileServiceException(FileServiceError.Unavailable, 503, null, "caído");
        await using var cache = NewCache();

        var ex = await Assert.ThrowsAsync<FileServiceException>(
            () => cache.GetAsync(id, new string('a', 64), null, null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Fact]
    public async Task DescargaDetenidaAMitad_SuperaElTimeout_LanzaUnavailable_YNoDejaTemporal()
    {
        var id = Guid.NewGuid();
        fileService.OpenStreams[id] = () => new StallingStream(new byte[] { 1, 2, 3 });
        await using var cache = NewCache(downloadTimeoutSeconds: 1);

        var ex = await Assert.ThrowsAsync<FileServiceException>(
            () => cache.GetAsync(id, new string('a', 64), null, null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
        Assert.Equal((SendCodes.AttachmentUnavailable, true), SmtpErrorClassifier.Classify(ex));
    }

    [Fact]
    public async Task CorteDeRedAlLeerElCuerpo_LanzaUnavailable()
    {
        var id = Guid.NewGuid();
        fileService.OpenStreams[id] = () => new FailingStream();
        await using var cache = NewCache();

        var ex = await Assert.ThrowsAsync<FileServiceException>(
            () => cache.GetAsync(id, new string('a', 64), null, null, TestContext.Current.CancellationToken));

        Assert.Equal(FileServiceError.Unavailable, ex.Error);
    }

    [Fact]
    public void PrepareDirectory_BorraTemporalesHuerfanos_YConservaLosRecientes()
    {
        Directory.CreateDirectory(FileServiceBatchCache.DirectoryPath);
        var stale = Path.Combine(FileServiceBatchCache.DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        var recent = Path.Combine(FileServiceBatchCache.DirectoryPath, $"{Guid.NewGuid():N}.tmp");
        File.WriteAllBytes(stale, [1]);
        File.WriteAllBytes(recent, [2]);
        File.SetLastWriteTimeUtc(stale, DateTime.UtcNow - FileServiceBatchCache.StaleAge - TimeSpan.FromMinutes(5));
        try
        {
            FileServiceBatchCache.PrepareDirectory(NullLogger.Instance);

            Assert.False(File.Exists(stale));
            Assert.True(File.Exists(recent));
        }
        finally
        {
            File.Delete(stale);
            File.Delete(recent);
        }
    }

    [Fact]
    public void CarpetaQueEsUnEnlace_UsaOtra_YNoBorraEnElDestino()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Usa una junction de Windows");
        var root = Directory.CreateTempSubdirectory("mail-cache-").FullName;
        var target = Directory.CreateDirectory(Path.Combine(root, "ajena")).FullName;
        var link = Path.Combine(root, "mail-services-fs");
        var foreign = Path.Combine(target, "x.tmp");
        File.WriteAllBytes(foreign, [1]);
        File.SetLastWriteTimeUtc(foreign, DateTime.UtcNow.AddDays(-1));
        using (var mklink = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo("cmd.exe", ["/c", "mklink", "/J", link, target]) { CreateNoWindow = true })!)
        {
            mklink.WaitForExit();
            Assert.Equal(0, mklink.ExitCode);
        }

        try
        {
            var used = FileServiceBatchCache.EnsureDirectory(link, NullLogger.Instance);
            FileServiceBatchCache.PrepareDirectory(link, NullLogger.Instance);

            Assert.StartsWith(link + "-", used, StringComparison.Ordinal);
            Assert.True(Directory.Exists(used));
            Assert.Equal(used, FileServiceBatchCache.EnsureDirectory(link, NullLogger.Instance));
            Assert.True(File.Exists(foreign));
        }
        finally
        {
            Directory.Delete(link);
            Directory.Delete(root, recursive: true);
        }
    }

    /// Entrega unos bytes y luego se queda esperando hasta que lo cancelen (descarga detenida).
    private sealed class StallingStream(byte[] first) : Stream
    {
        private bool sent;

        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            if (!sent)
            {
                sent = true;
                first.CopyTo(buffer);
                return first.Length;
            }

            await Task.Delay(Timeout.Infinite, cancellationToken).ConfigureAwait(false);
            return 0;
        }

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }

    private sealed class FailingStream : Stream
    {
        public override bool CanRead => true;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

        public override ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default) =>
            throw new IOException("conexión cortada");

        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override void Flush() { }
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    }
}
