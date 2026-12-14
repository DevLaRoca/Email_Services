namespace Mail.Api.Http;

public sealed class MailApiException(int status, string code, string title, IReadOnlyDictionary<string, object?>? extensions = null)
    : Exception(title)
{
    public int Status { get; } = status;
    public string Code { get; } = code;
    public string Title { get; } = title;
    public IReadOnlyDictionary<string, object?>? Extensions { get; } = extensions;
}
