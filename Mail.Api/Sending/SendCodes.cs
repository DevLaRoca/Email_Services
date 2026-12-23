namespace Mail.Api.Sending;

public static class SendCodes
{
    public const string Timeout = "SMTP_TIMEOUT";
    public const string Connection = "SMTP_CONNECTION";
    public const string Temporary = "SMTP_TEMPORARY";
    public const string Error = "SMTP_ERROR";
    public const string Auth = "SMTP_AUTH";
    public const string Rejected = "SMTP_REJECTED";
    public const string Config = "SMTP_CONFIG";
    public const string AttachmentUnavailable = "ATTACHMENT_UNAVAILABLE";
    public const string AttachmentNotFound = "ATTACHMENT_NOT_FOUND";
    public const string AttachmentExpired = "ATTACHMENT_EXPIRED";
    public const string AttachmentForbidden = "ATTACHMENT_FORBIDDEN";
    public const string AttachmentCorrupt = "ATTACHMENT_CORRUPT";

    /// Mensaje que se guarda en EmailMessage.LastErrorMessage y ve el cliente en GET: fijo por código,
    /// sin host, usuario ni texto del servidor. El detalle va en EmailAttempt.ErrorMessage y en el log.
    public static string PublicMessage(string code) => code switch
    {
        Timeout => "Tiempo de espera agotado con el servidor de correo",
        Connection => "No se pudo conectar con el servidor de correo",
        Temporary => "El servidor de correo rechazó temporalmente el envío",
        Auth => "Error de autenticación con el servidor de correo",
        Rejected => "El servidor de correo rechazó el mensaje o sus destinatarios",
        Config => "Configuración de envío inválida",
        AttachmentUnavailable => "Un adjunto no está disponible",
        AttachmentNotFound => "Un adjunto ya no existe en File Service",
        AttachmentExpired => "Un adjunto venció",
        AttachmentForbidden => "File Service ya no permite el acceso a un adjunto",
        AttachmentCorrupt => "Un adjunto no coincide con el archivo original",
        _ => "Error al enviar el correo",
    };
}
