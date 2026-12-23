using Mail.Api.Data;
using Mail.Api.Domain;
using Microsoft.EntityFrameworkCore;

namespace Mail.Api.Observability;

public sealed record QueueSnapshot(IReadOnlyDictionary<EmailPriority, int> PendingByPriority, int OldestPendingSeconds);

public sealed class QueueStats(MailDbContext db, TimeProvider time)
{
    public async Task<QueueSnapshot> ReadAsync(CancellationToken ct)
    {
        var now = time.GetUtcNow().UtcDateTime;
        var grouped = await db.EmailMessages.AsNoTracking()
            .Where(e => e.Status == EmailStatus.Queued)
            .GroupBy(e => e.Priority)
            .Select(g => new { Priority = g.Key, Count = g.Count() })
            .ToListAsync(ct).ConfigureAwait(false);
        var oldest = await db.EmailMessages.AsNoTracking()
            .Where(e => e.Status == EmailStatus.Queued && e.NextAttemptAt <= now)
            .MinAsync(e => (DateTime?)e.NextAttemptAt, ct).ConfigureAwait(false);

        var pending = Enum.GetValues<EmailPriority>().ToDictionary(p => p, p => grouped.FirstOrDefault(g => g.Priority == p)?.Count ?? 0);
        var seconds = oldest is null ? 0 : (int)Math.Min(int.MaxValue, Math.Max(0, (now - oldest.Value).TotalSeconds));
        return new QueueSnapshot(pending, seconds);
    }
}
