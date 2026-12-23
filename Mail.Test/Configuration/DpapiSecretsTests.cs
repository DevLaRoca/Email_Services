using System.Runtime.Versioning;
using Mail.Api.Configuration;
using Microsoft.Extensions.Configuration;

namespace Mail.Test.Configuration;

public sealed class DpapiSecretsTests
{
    [Fact]
    [SupportedOSPlatform("windows")]
    public void ValorProtegido_SeDescifraAlTextoPlano()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI solo en Windows");
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Password"] = DpapiSecrets.Protect("clave-secreta") });

        configuration.AddDpapiSecrets();

        Assert.Equal("clave-secreta", configuration["Smtp:Password"]);
    }

    [Fact]
    [SupportedOSPlatform("windows")]
    public void ClaveSinPrefijo_NoCambia()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI solo en Windows");
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?>
        {
            ["Smtp:Password"] = DpapiSecrets.Protect("x"),
            ["Smtp:Host"] = "smtp.test",
        });

        configuration.AddDpapiSecrets();

        Assert.Equal("smtp.test", configuration["Smtp:Host"]);
    }

    [Fact]
    public void Base64Invalido_LanzaConLaClaveSinElValor()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "DPAPI solo en Windows");
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Password"] = "dpapi:no-es-base64" });

        var ex = Assert.Throws<InvalidOperationException>(() =>
        {
            configuration.AddDpapiSecrets();
        });

        Assert.Contains("Smtp:Password", ex.Message, StringComparison.Ordinal);
        Assert.DoesNotContain("no-es-base64", ex.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void SinClavesDpapi_NoAgregaFuentes()
    {
        var configuration = new ConfigurationManager();
        configuration.AddInMemoryCollection(new Dictionary<string, string?> { ["Smtp:Host"] = "smtp.test" });
        var sources = configuration.Sources.Count;

        configuration.AddDpapiSecrets();

        Assert.Equal(sources, configuration.Sources.Count);
    }
}
