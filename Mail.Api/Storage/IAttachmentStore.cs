namespace Mail.Api.Storage;

public interface IAttachmentStore
{
    /// Carpeta raíz absoluta de los adjuntos. Única fuente de verdad: la limpieza de huérfanos recorre esta carpeta.
    string RootPath { get; }

    Task<StoredAttachment> SaveAsync(Guid batchId, int index, string fileName, Stream content, CancellationToken ct);
    Task DeleteAsync(string storageRef, CancellationToken ct);

    /// null si el archivo no existe o la ruta sale de la raíz.
    Stream? OpenRead(string storageRef);
}

public sealed record StoredAttachment(string StorageRef, long SizeBytes);
