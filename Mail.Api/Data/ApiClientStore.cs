using Mail.Api.Security;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Mail.Api.Data;

public sealed class ApiClientStore(MailDbContext db, IMemoryCache cache) : IApiClientStore
{
    // Solo se cachean aciertos: hasta 60 s (una key desactivada deja de valer en ≤ 60 s), sin pasar de su ExpiresAt.
    // Las keys no encontradas no se cachean, para que una key recién dada de alta funcione de inmediato.
    // El freno a barridos de keys es el rate limit de la Fase 3 (ES-3).
    private static readonly TimeSpan CacheDuration = TimeSpan.FromSeconds(60);

    public async Task<ApiClientIdentity?> FindActiveByKeyHashAsync(byte[] keyHash, CancellationToken ct)
    {
        var cacheKey = "apikey:" + Convert.ToHexString(keyHash);
        if (cache.TryGetValue(cacheKey, out ApiClientIdentity? cached) && cached is not null)
        {
            return cached;
        }

        var now = DateTime.UtcNow;
        var found = await db.ApiClients
            .AsNoTracking()
            .Where(c => c.KeyHash == keyHash && c.Active && (c.ExpiresAt == null || c.ExpiresAt > now))
            .Select(c => new
            {
                Identity = new ApiClientIdentity(c.ApiClientId, c.SourceApp, c.CanSend, c.CanAdmin),
                c.ExpiresAt,
            })
            .FirstOrDefaultAsync(ct);

        if (found is null)
        {
            return null;
        }

        var duration = CacheDuration;
        if (found.ExpiresAt is { } expiresAt && expiresAt - now < duration)
        {
            duration = expiresAt - now;
        }

        cache.Set(cacheKey, found.Identity, duration);
        return found.Identity;
    }
}
