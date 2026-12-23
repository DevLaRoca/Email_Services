using Mail.Api.Security;

namespace Mail.Test;

public sealed class FakeApiClientStore : IApiClientStore
{
    private readonly Dictionary<string, ApiClientIdentity> _clients = [];

    public bool ThrowOnLookup { get; set; }

    public FakeApiClientStore Add(string key, ApiClientIdentity identity)
    {
        _clients[Convert.ToHexString(ApiKeyHasher.Hash(key))] = identity;
        return this;
    }

    public Task<ApiClientIdentity?> FindActiveByKeyHashAsync(byte[] keyHash, CancellationToken ct)
    {
        if (ThrowOnLookup)
        {
            throw new InvalidOperationException("secreto-interno-de-prueba");
        }

        return Task.FromResult(_clients.GetValueOrDefault(Convert.ToHexString(keyHash)));
    }
}
