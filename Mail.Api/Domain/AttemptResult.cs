namespace Mail.Api.Domain;

public enum AttemptResult
{
    Sent,
    PartiallySent,
    TransientError,
    PermanentError,
}
