namespace Mail.Api.Security;

public interface IApiClientStore
{
    /// Cliente activo y no vencido (ExpiresAt null o > UtcNow) con ese hash; null si no hay.
    Task<ApiClientIdentity?> FindActiveByKeyHashAsync(byte[] keyHash, CancellationToken ct);
}

public sealed record ApiClientIdentity(int ApiClientId, string SourceApp, bool CanSend, bool CanAdmin);
