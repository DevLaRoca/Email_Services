using System.Linq.Expressions;
using Mail.Api.Data;
using Mail.Api.Domain;
using Mail.Api.Storage;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mail.Api.Retention;

public sealed record RetentionResult(int BodiesPurged, int AttachmentsPurged, int RecordsDeleted, int OrphanFilesDeleted);

public sealed partial class RetentionJob(
    MailDbContext db,
    IAttachmentStore store,
    IOptions<RetentionOptions> options,
    TimeProvider time,
    ILogger<RetentionJob> logger)
{
    private const int OrphanQueryBlock = 500;

    private static readonly Expression<Func<EmailMessage, bool>> Purgable =
        e => e.Status == EmailStatus.Sent || e.Status == EmailStatus.PartiallySent || e.Status == EmailStatus.Cancelled;

    private static readonly Expression<Func<EmailMessage, bool>> Finished =
        e => e.Status == EmailStatus.Sent || e.Status == EmailStatus.PartiallySent || e.Status == EmailStatus.Cancelled || e.Status == EmailStatus.Failed;

    public async Task<RetentionResult> RunAsync(CancellationToken ct)
    {
        var settings = options.Value;
        var now = time.GetUtcNow().UtcDateTime;
        var bodyLimit = now.AddDays(-settings.BodyDays);
        var recordLimit = now.AddDays(-settings.RecordDays);
        var batch = Math.Max(1, settings.BatchSize);

        var attachmentsPurged = await PurgeAttachmentsAsync(now, bodyLimit, batch, ct).ConfigureAwait(false);
        var bodiesPurged = await PurgeBodiesAsync(bodyLimit, batch, ct).ConfigureAwait(false);
        var recordsDeleted = await DeleteRecordsAsync(recordLimit, batch, ct).ConfigureAwait(false);
        var orphans = await DeleteOrphansAsync(now, ct).ConfigureAwait(false);
        return new RetentionResult(bodiesPurged, attachmentsPurged, recordsDeleted, orphans);
    }

    private async Task<int> PurgeAttachmentsAsync(DateTime now, DateTime bodyLimit, int batch, CancellationToken ct)
    {
        var count = 0;
        long lastId = 0;
        while (true)
        {
            var cursor = lastId;
            var items = await db.EmailAttachments
                .Where(a => a.PurgedAt == null && a.EmailAttachmentId > cursor && a.Email.CreatedAt < bodyLimit)
                .Where(a => a.Email.Status == EmailStatus.Sent || a.Email.Status == EmailStatus.PartiallySent || a.Email.Status == EmailStatus.Cancelled)
                .OrderBy(a => a.EmailAttachmentId)
                .Take(batch)
                .ToListAsync(ct).ConfigureAwait(false);
            if (items.Count == 0)
            {
                return count;
            }

            lastId = items[^1].EmailAttachmentId;
            var marked = 0;
            foreach (var item in items)
            {
                if (item.StorageKind == AttachmentStorageKind.Disk && !await TryDeleteAsync(item.StorageRef, ct).ConfigureAwait(false))
                {
                    continue;
                }

                item.PurgedAt = now;
                marked++;
            }

            await db.SaveChangesAsync(ct).ConfigureAwait(false);
            db.ChangeTracker.Clear();
            count += marked;
        }
    }

    private async Task<int> PurgeBodiesAsync(DateTime bodyLimit, int batch, CancellationToken ct)
    {
        var count = 0;
        while (true)
        {
            var ids = await db.EmailMessages.Where(Purgable)
                .Where(e => e.CreatedAt < bodyLimit && e.Body != null)
                .Select(e => e.EmailId).Take(batch)
                .ToListAsync(ct).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return count;
            }

            count += await db.EmailMessages.Where(e => ids.Contains(e.EmailId))
                .ExecuteUpdateAsync(s => s.SetProperty(e => e.Body, (string?)null), ct).ConfigureAwait(false);
        }
    }

    private async Task<int> DeleteRecordsAsync(DateTime recordLimit, int batch, CancellationToken ct)
    {
        var count = 0;
        while (true)
        {
            var ids = await db.EmailMessages.Where(Finished)
                .Where(e => e.CreatedAt < recordLimit)
                .Select(e => e.EmailId).Take(batch)
                .ToListAsync(ct).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return count;
            }

            var files = await db.EmailAttachments
                .Where(a => ids.Contains(a.EmailId) && a.StorageKind == AttachmentStorageKind.Disk && a.PurgedAt == null)
                .Select(a => a.StorageRef)
                .ToListAsync(ct).ConfigureAwait(false);
            foreach (var file in files)
            {
                await TryDeleteAsync(file, ct).ConfigureAwait(false);
            }

            var deleted = await db.EmailMessages.Where(e => ids.Contains(e.EmailId)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (deleted == 0)
            {
                return count;
            }

            count += deleted;
        }
    }

    private async Task<int> DeleteOrphansAsync(DateTime now, CancellationToken ct)
    {
        var root = store.RootPath;
        if (!Directory.Exists(root))
        {
            return 0;
        }

        var limit = now.AddHours(-options.Value.OrphanMinAgeHours);
        var candidates = Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories)
            .Where(f => File.GetLastWriteTimeUtc(f) < limit)
            .Select(f => Path.GetRelativePath(root, f).Replace('\\', '/'))
            .ToList();

        var deleted = 0;
        foreach (var block in candidates.Chunk(OrphanQueryBlock))
        {
            var refs = block;
            var referenced = (await db.EmailAttachments
                .Where(a => a.StorageKind == AttachmentStorageKind.Disk && a.PurgedAt == null && refs.Contains(a.StorageRef))
                .Select(a => a.StorageRef)
                .ToListAsync(ct).ConfigureAwait(false)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            foreach (var file in block.Where(f => !referenced.Contains(f)))
            {
                if (await TryDeleteAsync(file, ct).ConfigureAwait(false))
                {
                    deleted++;
                }
            }
        }

        RemoveEmptyDirectories(root);
        return deleted;
    }

    private void RemoveEmptyDirectories(string root)
    {
        foreach (var directory in Directory.GetDirectories(root, "*", SearchOption.AllDirectories).OrderByDescending(d => d.Length))
        {
            try
            {
                if (!Directory.EnumerateFileSystemEntries(directory).Any())
                {
                    Directory.Delete(directory);
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                LogDirectoryFailed(logger, directory, ex);
            }
        }
    }

    private async Task<bool> TryDeleteAsync(string storageRef, CancellationToken ct)
    {
        try
        {
            await store.DeleteAsync(storageRef, ct).ConfigureAwait(false);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            LogDeleteFailed(logger, storageRef, ex);
            return false;
        }
    }

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo borrar el archivo {StorageRef}; se reintenta en la siguiente corrida")]
    private static partial void LogDeleteFailed(ILogger logger, string storageRef, Exception exception);

    [LoggerMessage(Level = LogLevel.Warning, Message = "No se pudo eliminar la carpeta vacía {Directory}")]
    private static partial void LogDirectoryFailed(ILogger logger, string directory, Exception exception);
}
