using Mail.Api.Domain;
using Mail.Api.Emails;

namespace Mail.Test.Emails;

public class RecipientMergerTests
{
    [Fact]
    public void SumaPedidoYPlantilla()
    {
        var set = RecipientMerger.Merge(["a@x.com"], null, null, "b@x.com", "c@x.com", null);

        Assert.Equal(
            [("a@x.com", RecipientKind.To), ("b@x.com", RecipientKind.To), ("c@x.com", RecipientKind.Cc)],
            set.Valid);
        Assert.True(set.AnyInput);
    }

    [Fact]
    public void DireccionEnToYCc_QuedaSoloEnTo_SinDistinguirMayusculas()
    {
        var set = RecipientMerger.Merge(["A@X.com"], ["a@x.com"], ["a@X.COM"], null, null, null);

        Assert.Equal([("A@X.com", RecipientKind.To)], set.Valid);
    }

    [Fact]
    public void SeparaPorPuntoYComaYComa()
    {
        var set = RecipientMerger.Merge(["a@x.com; b@x.com, c@x.com"], null, null, null, null, null);

        Assert.Equal(["a@x.com", "b@x.com", "c@x.com"], set.Valid.Select(v => v.Address));
    }

    [Fact]
    public void InvalidasVanAInvalidSinRepetir()
    {
        var set = RecipientMerger.Merge(["malo", "ok@x.com", "malo"], ["MALO"], null, null, null, null);

        Assert.Equal(["malo"], set.Invalid);
        Assert.Single(set.Valid);
    }

    [Fact]
    public void ConNombreParaMostrar_EsInvalida()
    {
        var set = RecipientMerger.Merge(["Juan <j@x.com>"], null, null, null, null, null);

        Assert.Empty(set.Valid);
        Assert.Single(set.Invalid);
    }

    [Fact]
    public void SinEntradas_AnyInputFalso()
    {
        var set = RecipientMerger.Merge(null, [" "], null, null, null, null);

        Assert.False(set.AnyInput);
    }
}
