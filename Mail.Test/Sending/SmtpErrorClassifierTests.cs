using System.Net.Sockets;
using Mail.Api.Sending;
using MailKit;
using MailKit.Net.Smtp;
using MailKit.Security;

namespace Mail.Test.Sending;

public class SmtpErrorClassifierTests
{
    [Fact]
    public void Autenticacion_EsPermanente() =>
        Assert.Equal((SendCodes.Auth, false), SmtpErrorClassifier.Classify(new AuthenticationException("mal")));

    [Fact]
    public void Tls_EsConfigPermanente() =>
        Assert.Equal((SendCodes.Config, false), SmtpErrorClassifier.Classify(new SslHandshakeException("tls", new InvalidOperationException())));

    [Fact]
    public void Smtp421_EsTransitorio() =>
        Assert.Equal((SendCodes.Temporary, true), SmtpErrorClassifier.Classify(Command(SmtpStatusCode.ServiceNotAvailable)));

    [Fact]
    public void Smtp550_EsPermanente() =>
        Assert.Equal((SendCodes.Rejected, false), SmtpErrorClassifier.Classify(Command(SmtpStatusCode.MailboxUnavailable)));

    [Fact]
    public void Timeout_EsTransitorio()
    {
        Assert.Equal((SendCodes.Timeout, true), SmtpErrorClassifier.Classify(new TimeoutException()));
        Assert.Equal((SendCodes.Timeout, true), SmtpErrorClassifier.Classify(new OperationCanceledException()));
    }

    [Fact]
    public void Conexion_EsTransitoria()
    {
        Assert.Equal((SendCodes.Connection, true), SmtpErrorClassifier.Classify(new SmtpProtocolException("x")));
        Assert.Equal((SendCodes.Connection, true), SmtpErrorClassifier.Classify(new IOException("x")));
        Assert.Equal((SendCodes.Connection, true), SmtpErrorClassifier.Classify(new SocketException()));
        Assert.Equal((SendCodes.Connection, true), SmtpErrorClassifier.Classify(new ServiceNotConnectedException("x")));
    }

    [Fact]
    public void ExcepcionesPropias_SonPermanentes()
    {
        Assert.Equal((SendCodes.AttachmentUnavailable, false), SmtpErrorClassifier.Classify(new AttachmentUnavailableException("x")));
        Assert.Equal((SendCodes.Config, false), SmtpErrorClassifier.Classify(new SendingConfigException("x")));
    }

    [Fact]
    public void OrigenDeReportesCaido_EsTransitorio() =>
        Assert.Equal((SendCodes.AttachmentUnavailable, true), SmtpErrorClassifier.Classify(new Mail.Api.Storage.ReportSourceUnavailableException("x")));

    [Fact]
    public void Desconocida_FallaDeInmediato() =>
        Assert.Equal((SendCodes.Error, false), SmtpErrorClassifier.Classify(new InvalidOperationException("x")));

    [Fact]
    public void ExcepcionInterna_SeClasifica() =>
        Assert.Equal((SendCodes.Timeout, true), SmtpErrorClassifier.Classify(new InvalidOperationException("x", new TimeoutException())));

    private static SmtpCommandException Command(SmtpStatusCode status) => new(SmtpErrorCode.UnexpectedStatusCode, status, "respuesta");
}
