using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;

namespace Mail.Api.Configuration;

public static class DpapiSecrets
{
    public const string Prefix = "dpapi:";
    // Debe coincidir con deploy/protect-secret.ps1 (misma entropía y scope LocalMachine) o los secretos no se descifran.
    // Queda "csd-mail" (nombre anterior del servicio) a propósito: cambiarla invalida todos los dpapi: ya generados.
    internal static readonly byte[] Entropy = "csd-mail"u8.ToArray();

    public static IConfigurationManager AddDpapiSecrets(this IConfigurationManager configuration)
    {
        var decrypted = new Dictionary<string, string?>();
        foreach (var (key, value) in configuration.AsEnumerable())
        {
            if (value is null || !value.StartsWith(Prefix, StringComparison.Ordinal))
            {
                continue;
            }

            if (!OperatingSystem.IsWindows())
            {
                throw new InvalidOperationException($"La clave '{key}' usa dpapi: y DPAPI solo existe en Windows");
            }

            try
            {
                decrypted[key] = Unprotect(value);
            }
            catch (Exception ex) when (ex is FormatException or CryptographicException)
            {
                throw new InvalidOperationException($"No se pudo descifrar la clave '{key}' (dpapi:)", ex);
            }
        }

        if (decrypted.Count > 0)
        {
            configuration.AddInMemoryCollection(decrypted);
        }

        return configuration;
    }

    [SupportedOSPlatform("windows")]
    internal static string Protect(string plain)
    {
        var bytes = ProtectedData.Protect(Encoding.UTF8.GetBytes(plain), Entropy, DataProtectionScope.LocalMachine);
        return Prefix + Convert.ToBase64String(bytes);
    }

    [SupportedOSPlatform("windows")]
    internal static string Unprotect(string protectedValue)
    {
        var base64 = protectedValue.StartsWith(Prefix, StringComparison.Ordinal) ? protectedValue[Prefix.Length..] : protectedValue;
        var bytes = ProtectedData.Unprotect(Convert.FromBase64String(base64), Entropy, DataProtectionScope.LocalMachine);
        return Encoding.UTF8.GetString(bytes);
    }
}
