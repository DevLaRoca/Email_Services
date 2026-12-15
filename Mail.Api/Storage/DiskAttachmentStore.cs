using System.Globalization;
using Microsoft.Extensions.Options;

namespace Mail.Api.Storage;

public sealed class AttachmentsOptions
{
    public string Path { get; set; } = "attachments";
}

public sealed class DiskAttachmentStore(IOptions<AttachmentsOptions> options) : IAttachmentStore
{
    private const int MaxNameLength = 100;

    public string RootPath
    {
        get
        {
            var path = options.Value.Path;
            return System.IO.Path.GetFullPath(System.IO.Path.IsPathRooted(path) ? path : System.IO.Path.Combine(AppContext.BaseDirectory, path));
        }
    }

    public async Task<StoredAttachment> SaveAsync(Guid batchId, int index, string fileName, Stream content, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var relative = string.Create(
            CultureInfo.InvariantCulture,
            $"{now:yyyy}/{now:MM}/{batchId:N}/{index:D2}-{Sanitize(fileName)}");
        var full = System.IO.Path.Combine(RootPath, relative);
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(full)!);

        await using var stream = new FileStream(full, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await content.CopyToAsync(stream, ct).ConfigureAwait(false);
        return new StoredAttachment(relative, stream.Length);
    }

    public Task DeleteAsync(string storageRef, CancellationToken ct)
    {
        // Con separador final: una carpeta hermana ("attachments2") no pasa el chequeo.
        var root = System.IO.Path.TrimEndingDirectorySeparator(RootPath) + System.IO.Path.DirectorySeparatorChar;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, storageRef));
        if (full.StartsWith(root, StringComparison.OrdinalIgnoreCase) && File.Exists(full))
        {
            File.Delete(full);
        }

        return Task.CompletedTask;
    }

    public Stream? OpenRead(string storageRef)
    {
        var root = System.IO.Path.TrimEndingDirectorySeparator(RootPath) + System.IO.Path.DirectorySeparatorChar;
        var full = System.IO.Path.GetFullPath(System.IO.Path.Combine(root, storageRef));
        if (!full.StartsWith(root, StringComparison.OrdinalIgnoreCase) || !File.Exists(full))
        {
            return null;
        }

        return new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.Read);
    }

    private static string Sanitize(string fileName)
    {
        var name = System.IO.Path.GetFileName(fileName.Replace('\\', '/'));
        foreach (var invalid in System.IO.Path.GetInvalidFileNameChars())
        {
            name = name.Replace(invalid, '_');
        }

        if (name.Length > MaxNameLength)
        {
            name = name[..MaxNameLength];
        }

        return name.Length == 0 ? "file" : name;
    }
}
