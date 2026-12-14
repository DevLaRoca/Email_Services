using System.Security.Cryptography;
using System.Text;

namespace Mail.Api.Security;

public static class ApiKeyHasher
{
    public static byte[] Hash(string key) => SHA256.HashData(Encoding.UTF8.GetBytes(key));
}
