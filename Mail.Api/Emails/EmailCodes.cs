namespace Mail.Api.Emails;

public static class EmailCodes
{
    public const string IdempotencyKeyRequired  = "IDEMPOTENCY_KEY_REQUIRED";   // 400
    public const string NoRecipients            = "EMAIL_NO_RECIPIENTS";        // 400
    public const string NoValidRecipients       = "EMAIL_NO_VALID_RECIPIENTS";  // 400
    public const string SubjectRequired         = "EMAIL_SUBJECT_REQUIRED";     // 400
    public const string BodyRequired            = "EMAIL_BODY_REQUIRED";        // 400
    public const string AttachmentInvalid       = "EMAIL_ATTACHMENT_INVALID";   // 400
    public const string AttachmentTooLarge      = "EMAIL_ATTACHMENT_TOO_LARGE"; // 400
    public const string AttachmentNotFound      = "ATTACHMENT_NOT_FOUND";       // 400
    public const string AttachmentForbidden     = "ATTACHMENT_FORBIDDEN";       // 400
    public const string AttachmentExpired       = "ATTACHMENT_EXPIRED";         // 400
    public const string AttachmentExpiresTooSoon = "EMAIL_ATTACHMENT_EXPIRES_TOO_SOON"; // 400
    public const string FileServiceUnavailable  = "FILE_SERVICE_UNAVAILABLE";   // 503
    public const string TemplateNotFound        = "TEMPLATE_NOT_FOUND";         // 400
    public const string TemplateDataMissing     = "TEMPLATE_DATA_MISSING";      // 400
}
