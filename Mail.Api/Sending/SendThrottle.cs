using System.Threading.RateLimiting;
using Microsoft.Extensions.Options;

namespace Mail.Api.Sending;

/// <summary>
/// Solo suaviza el ritmo de envío dentro de cada instancia. El límite real de <c>Sending:MaxPerMinute</c>
/// es el global contado en SQL al reclamar el lote (<c>EmailDispatcher.ClaimSql</c>).
/// </summary>
public sealed class SendThrottle : IDisposable
{
    private readonly TokenBucketRateLimiter? limiter;

    public SendThrottle(IOptions<SendingOptions> options)
    {
        var max = options.Value.MaxPerMinute;
        if (max > 0)
        {
            limiter = new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
            {
                TokenLimit = max,
                TokensPerPeriod = max,
                ReplenishmentPeriod = TimeSpan.FromMinutes(1),
                QueueLimit = int.MaxValue,
                AutoReplenishment = true,
            });
        }
    }

    /// Espera un permiso. MaxPerMinute ≤ 0 → no espera.
    public async ValueTask WaitAsync(CancellationToken ct)
    {
        if (limiter is null)
        {
            return;
        }

        using var lease = await limiter.AcquireAsync(1, ct).ConfigureAwait(false);
    }

    /// Para tests: intenta sin esperar.
    public bool TryAcquire()
    {
        if (limiter is null)
        {
            return true;
        }

        using var lease = limiter.AttemptAcquire(1);
        return lease.IsAcquired;
    }

    public void Dispose() => limiter?.Dispose();
}
