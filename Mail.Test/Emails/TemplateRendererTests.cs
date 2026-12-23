using Mail.Api.Http;
using Mail.Api.Emails;

namespace Mail.Test.Emails;

public class TemplateRendererTests
{
    [Fact]
    public void ReemplazaClaveSinDistinguirMayusculas()
    {
        var result = TemplateRenderer.Render("Hola {{ NOMBRE }}", new Dictionary<string, string?> { ["nombre"] = "Ana" });

        Assert.Equal("Hola Ana", result);
    }

    [Fact]
    public void CodificaHtmlEnCuerpoYNoEnAsunto()
    {
        var data = new Dictionary<string, string?> { ["X"] = "<script>" };

        Assert.Equal("&lt;script&gt;", TemplateRenderer.Render("{{X}}", data));
        Assert.Equal("<script>", TemplateRenderer.Render("{{X}}", data, htmlEncode: false));
    }

    [Fact]
    public void ClavesFaltantes_SalenEnMissingKeys()
    {
        var ex = Assert.Throws<MailApiException>(() =>
            TemplateRenderer.Render("{{A}} {{B}} {{A}} {{C}}", new Dictionary<string, string?> { ["C"] = "1" }));

        Assert.Equal(400, ex.Status);
        Assert.Equal(EmailCodes.TemplateDataMissing, ex.Code);
        Assert.Equal(["A", "B"], Assert.IsAssignableFrom<IEnumerable<string>>(ex.Extensions!["missingKeys"]));
    }

    [Fact]
    public void DatoNull_CuentaComoFaltante()
    {
        var ex = Assert.Throws<MailApiException>(() =>
            TemplateRenderer.Render("{{A}}", new Dictionary<string, string?> { ["A"] = null }));

        Assert.Equal(EmailCodes.TemplateDataMissing, ex.Code);
    }
}
