using Mail.Api.Domain;
using Mail.Api.Sending;

namespace Mail.Test.Sending;

public class TestModeRewriterTests
{
    private static readonly List<(string Address, RecipientKind Kind)> Originals =
    [
        ("a@dominio.com", RecipientKind.To),
        ("c@dominio.com", RecipientKind.Cc),
        ("b<x>@dominio.com", RecipientKind.Bcc),
    ];

    [Fact]
    public void Apagado_DevuelveSinCambios()
    {
        var result = TestModeRewriter.Apply(new TestModeOptions { RedirectTo = "" }, "Production", "Asunto", Originals);

        Assert.False(result.Active);
        Assert.Equal("Asunto", result.Subject);
        Assert.Equal(Originals, result.SendTo);
        Assert.Null(result.OriginalRecipientsNote);
    }

    [Fact]
    public void Activo_SoloRedireccion_SinCopias_RecortadoAlMaximo()
    {
        var options = new TestModeOptions { RedirectTo = "q1@qa.com; q2@qa.com;;q1@qa.com;q3@qa.com;q4@qa.com", MaxRecipients = 3 };

        var result = TestModeRewriter.Apply(options, "Staging", "Asunto", Originals);

        Assert.True(result.Active);
        Assert.Equal(
            [("q1@qa.com", RecipientKind.To), ("q2@qa.com", RecipientKind.To), ("q3@qa.com", RecipientKind.To)],
            result.SendTo);
    }

    [Fact]
    public void Activo_PrefijoSinDuplicar()
    {
        var options = new TestModeOptions { RedirectTo = "q@qa.com" };

        Assert.Equal("[PRUEBA] Asunto", TestModeRewriter.Apply(options, "Staging", "Asunto", Originals).Subject);
        Assert.Equal("[PRUEBA] Asunto", TestModeRewriter.Apply(options, "Staging", "[PRUEBA] Asunto", Originals).Subject);
    }

    [Fact]
    public void Activo_NotaConAmbienteYOriginalesCodificados()
    {
        var result = TestModeRewriter.Apply(new TestModeOptions { RedirectTo = "q@qa.com" }, "Staging", "Asunto", Originals);

        Assert.Contains("CORREO DE PRUEBA", result.OriginalRecipientsNote, StringComparison.Ordinal);
        Assert.Contains("Staging", result.OriginalRecipientsNote, StringComparison.Ordinal);
        Assert.Contains("a@dominio.com", result.OriginalRecipientsNote, StringComparison.Ordinal);
        Assert.Contains("c@dominio.com", result.OriginalRecipientsNote, StringComparison.Ordinal);
        Assert.DoesNotContain("<x>", result.OriginalRecipientsNote, StringComparison.Ordinal);
        Assert.Contains("&lt;x&gt;", result.OriginalRecipientsNote, StringComparison.Ordinal);
    }
}
