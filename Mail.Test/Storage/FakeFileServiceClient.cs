using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.Security.Cryptography;
using Mail.Api.Storage;

namespace Mail.Test.Storage;

public sealed class FakeFileServiceClient : IFileServiceClient
{
    public ConcurrentDictionary<Guid, FileAccessInfo> Access { get; } = new();

    public ConcurrentDictionary<Guid, byte[]> Content { get; } = new();

    public ConcurrentDictionary<Guid, FileServiceException> AccessErrors { get; } = new();

    public ConcurrentDictionary<Guid, FileServiceException> OpenErrors { get; } = new();

    public ConcurrentQueue<Guid> AccessCalls { get; } = new();

    public ConcurrentQueue<Guid> OpenCalls { get; } = new();

    public FileServiceException? OpenFailure { get; set; }

    /// Si se define para un fileId, OpenReadAsync devuelve este stream en lugar del contenido (p. ej. uno que se detiene).
    public ConcurrentDictionary<Guid, Func<Stream>> OpenStreams { get; } = new();

    public ConcurrentQueue<FileUploadRequest> Uploads { get; } = new();

    /// Falla de subida por FileName.
    public ConcurrentDictionary<string, FileServiceException> UploadErrors { get; } = new();

    /// Si se define, toda subida falla con esta excepción.
    public FileServiceException? UploadFailure { get; set; }

    /// Si se define, reemplaza el resultado de la subida (p. ej. para devolver un sha256 o size distintos).
    public Func<FileUploadResult, FileUploadResult>? UploadTransform { get; set; }

    public int UploadedFiles => uploadsByKey.Values.Distinct().Count();

    private readonly ConcurrentDictionary<string, Guid> uploadsByKey = new();

    public FileServiceProbe ProbeResult { get; set; } = FileServiceProbe.Healthy;

    public int ProbeCalls { get; private set; }

    public static string Sha256Of(byte[] content) => Convert.ToHexStringLower(SHA256.HashData(content));

    public Guid AddFile(byte[] content, string fileName = "doc.pdf", string contentType = "application/pdf",
        DateTimeOffset? expiresAt = null, DateTimeOffset? callerExpiresAt = null)
    {
        var id = Guid.NewGuid();
        Content[id] = content;
        Access[id] = new FileAccessInfo(true, "available", fileName, contentType, content.Length, Sha256Of(content), expiresAt, callerExpiresAt);
        return id;
    }

    public Task<FileAccessInfo> CheckAccessAsync(Guid fileId, string app, string? correlationId, CancellationToken ct)
    {
        AccessCalls.Enqueue(fileId);
        if (AccessErrors.TryGetValue(fileId, out var error))
        {
            throw error;
        }

        return Access.TryGetValue(fileId, out var info)
            ? Task.FromResult(info)
            : throw new FileServiceException(FileServiceError.NotFound, 404, "FILE_NOT_FOUND", "no existe");
    }

    public Task<Stream> OpenReadAsync(Guid fileId, string? correlationId, CancellationToken ct)
    {
        OpenCalls.Enqueue(fileId);
        if (OpenFailure is not null)
        {
            throw OpenFailure;
        }

        if (OpenErrors.TryGetValue(fileId, out var error))
        {
            throw error;
        }

        if (OpenStreams.TryGetValue(fileId, out var factory))
        {
            return Task.FromResult(factory());
        }

        return Content.TryGetValue(fileId, out var bytes)
            ? Task.FromResult<Stream>(new MemoryStream(bytes))
            : throw new FileServiceException(FileServiceError.NotFound, 404, "FILE_NOT_FOUND", "no existe");
    }

    public Task<FileUploadResult> UploadAsync(FileUploadRequest request, CancellationToken ct)
    {
        Uploads.Enqueue(request);
        if (UploadFailure is not null)
        {
            throw UploadFailure;
        }

        if (UploadErrors.TryGetValue(request.FileName, out var error))
        {
            throw error;
        }

        var created = false;
        var id = uploadsByKey.GetOrAdd(request.IdempotencyKey, _ =>
        {
            created = true;
            return Guid.NewGuid();
        });

        var bytes = request.Content.ToArray();
        var sha256 = Sha256Of(bytes);
        var expiresAt = DateTimeOffset.UtcNow.AddDays(30);
        Content[id] = bytes;
        Access[id] = new FileAccessInfo(true, "available", request.FileName, request.ContentType, bytes.Length, sha256, expiresAt, null);
        var result = new FileUploadResult(id, bytes.Length, sha256, expiresAt, created);
        return Task.FromResult(UploadTransform is null ? result : UploadTransform(result));
    }

    public Task<FileServiceProbe> ProbeAsync(CancellationToken ct)
    {
        ProbeCalls++;
        return Task.FromResult(ProbeResult);
    }
}

public sealed class FakeMeterFactory : IMeterFactory
{
    private readonly List<Meter> meters = [];

    public Meter Create(MeterOptions options)
    {
        var meter = new Meter(options.Name, options.Version);
        meters.Add(meter);
        return meter;
    }

    public void Dispose() => meters.ForEach(m => m.Dispose());
}
