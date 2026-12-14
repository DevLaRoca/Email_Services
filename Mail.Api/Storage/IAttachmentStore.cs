namespace Mail.Api.Storage;

public interface IAttachmentStore
{
    Task<StoredAttachment> SaveAsync(Guid batchId, int index, string fileName, Stream content, CancellationToken ct);
    Task DeleteAsync(string storageRef, CancellationToken ct);
}

public sealed record StoredAttachment(string StorageRef, long SizeBytes);
