using System.Linq.Expressions;
using Mail.Api.Data;
using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace Mail.Api.Retention;

public sealed record RetentionResult(int BodiesPurged, int AttachmentsPurged, int RecordsDeleted);

public sealed class RetentionJob(
    MailDbContext db,
    IOptions<RetentionOptions> options,
    TimeProvider time)
{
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
        return new RetentionResult(bodiesPurged, attachmentsPurged, recordsDeleted);
    }

    private async Task<int> PurgeAttachmentsAsync(DateTime now, DateTime bodyLimit, int batch, CancellationToken ct)
    {
        var count = 0;
        while (true)
        {
            var ids = await db.EmailAttachments
                .Where(a => a.PurgedAt == null && a.Email.CreatedAt < bodyLimit)
                .Where(a => a.Email.Status == EmailStatus.Sent || a.Email.Status == EmailStatus.PartiallySent || a.Email.Status == EmailStatus.Cancelled)
                .OrderBy(a => a.EmailAttachmentId)
                .Select(a => a.EmailAttachmentId).Take(batch)
                .ToListAsync(ct).ConfigureAwait(false);
            if (ids.Count == 0)
            {
                return count;
            }

            var marked = await db.EmailAttachments.Where(a => ids.Contains(a.EmailAttachmentId))
                .ExecuteUpdateAsync(s => s.SetProperty(a => a.PurgedAt, now), ct).ConfigureAwait(false);
            if (marked == 0)
            {
                return count;
            }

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

            var deleted = await db.EmailMessages.Where(e => ids.Contains(e.EmailId)).ExecuteDeleteAsync(ct).ConfigureAwait(false);
            if (deleted == 0)
            {
                return count;
            }

            count += deleted;
        }
    }
}
