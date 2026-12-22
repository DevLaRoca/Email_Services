using Mail.Api.Storage;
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

    [Theory]
    [InlineData(FileServiceError.Unavailable, "ATTACHMENT_UNAVAILABLE", true)]
    [InlineData(FileServiceError.Misconfigured, "ATTACHMENT_UNAVAILABLE", true)]
    [InlineData(FileServiceError.NotFound, "ATTACHMENT_NOT_FOUND", false)]
    [InlineData(FileServiceError.Expired, "ATTACHMENT_EXPIRED", false)]
    [InlineData(FileServiceError.Forbidden, "ATTACHMENT_FORBIDDEN", false)]
    [InlineData(FileServiceError.InvalidRequest, "ATTACHMENT_FORBIDDEN", false)]
    public void FileService_SeClasificaPorError(FileServiceError error, string code, bool transient) =>
        Assert.Equal((code, transient), SmtpErrorClassifier.Classify(new FileServiceException(error, null, null, "x")));

    [Fact]
    public void FileServiceUnavailableConInnerTimeout_GanaLaReglaDeFileService() =>
        Assert.Equal(("ATTACHMENT_UNAVAILABLE", true), SmtpErrorClassifier.Classify(
            new FileServiceException(FileServiceError.Unavailable, null, null, "x", new TimeoutException())));

    [Fact]
    public void FileServiceNotFoundConInnerIO_GanaLaReglaDeFileService() =>
        Assert.Equal(("ATTACHMENT_NOT_FOUND", false), SmtpErrorClassifier.Classify(
            new FileServiceException(FileServiceError.NotFound, null, null, "x", new IOException())));

    [Fact]
    public void AdjuntoCorrupto_EsPermanente() =>
        Assert.Equal(("ATTACHMENT_CORRUPT", false), SmtpErrorClassifier.Classify(new AttachmentCorruptException("x")));

    [Fact]
    public void Desconocida_FallaDeInmediato() =>
        Assert.Equal((SendCodes.Error, false), SmtpErrorClassifier.Classify(new InvalidOperationException("x")));

    [Fact]
    public void ExcepcionInterna_SeClasifica() =>
        Assert.Equal((SendCodes.Timeout, true), SmtpErrorClassifier.Classify(new InvalidOperationException("x", new TimeoutException())));

    private static SmtpCommandException Command(SmtpStatusCode status) => new(SmtpErrorCode.UnexpectedStatusCode, status, "respuesta");
}
