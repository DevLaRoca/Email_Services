namespace Mail.Api.Domain;

public enum EmailStatus
{
    Queued,
    Sending,
    Sent,
    PartiallySent,
    Failed,
    Cancelled,
}
