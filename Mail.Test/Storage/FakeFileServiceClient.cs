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

    public bool ProbeResult { get; set; } = true;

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

    public Task<bool> ProbeAsync(CancellationToken ct)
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
