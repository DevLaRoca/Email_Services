using System.Text.RegularExpressions;
using Mail.Api.Domain;
using Mail.Api.Sending;

namespace Mail.Test.Sending;

public sealed class EmailLayoutRendererTests
{
    private const string Default = "Departamento de Sistemas";

    private static string Normalize(string html) => Regex.Replace(html, @"\s+", " ").Trim();

    [Fact]
    public void Corporativo_IgualAlBodyMailLegacy()
    {
        var expected = File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Sending", "Fixtures", "bodymail-legacy.html"));

        var html = EmailLayoutRenderer.Render("<p>Contenido</p>", EmailLayout.Corporativo, null, Default);

        Assert.Equal(Normalize(expected), Normalize(html));
    }

    [Fact]
    public void Ninguno_DejaElContenidoIgual() =>
        Assert.Equal("<p>x</p>", EmailLayoutRenderer.Render("<p>x</p>", EmailLayout.Ninguno, "Ventas", Default));

    [Fact]
    public void FirmaPropia_SeUsa()
    {
        var html = EmailLayoutRenderer.Render("<p>x</p>", EmailLayout.Corporativo, "Ventas", Default);

        Assert.Contains(">Ventas</p>", html);
        Assert.Contains("Atentamente,", html);
    }

    [Theory]
    [InlineData("")]
    [InlineData("-")]
    public void FirmaVaciaODeUnCaracter_SinBloque(string signature) =>
        Assert.DoesNotContain("Atentamente,", EmailLayoutRenderer.Render("<p>x</p>", EmailLayout.Corporativo, signature, Default));

    [Fact]
    public void FirmaConHtml_SeCodifica()
    {
        var html = EmailLayoutRenderer.Render("<p>x</p>", EmailLayout.Corporativo, "<b>x</b>", Default);

        Assert.Contains("&lt;b&gt;x&lt;/b&gt;", html);
        Assert.DoesNotContain("<b>x</b>", html);
    }

    [Fact]
    public void FirmaNula_UsaLaPorDefectoConfigurada() =>
        Assert.Contains(">Contabilidad</p>", EmailLayoutRenderer.Render("<p>x</p>", EmailLayout.Corporativo, null, "Contabilidad"));
}
