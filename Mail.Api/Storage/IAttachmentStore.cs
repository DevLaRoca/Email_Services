namespace Mail.Api.Storage;

public interface IAttachmentStore
{
    Task<StoredAttachment> SaveAsync(Guid batchId, int index, string fileName, Stream content, CancellationToken ct);
    Task DeleteAsync(string storageRef, CancellationToken ct);

    /// null si el archivo no existe o la ruta sale de la raíz.
    Stream? OpenRead(string storageRef);
}

public sealed record StoredAttachment(string StorageRef, long SizeBytes);
