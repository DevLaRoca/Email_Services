using Mail.Api.Sending;

namespace Mail.Test.Observability;

public sealed class FakeSmtpProbe : ISmtpProbe
{
    private int calls;

    public Exception? Fail { get; set; }

    public int Calls => Volatile.Read(ref calls);

    public Task ProbeAsync(CancellationToken ct)
    {
        Interlocked.Increment(ref calls);
        return Fail is null ? Task.CompletedTask : Task.FromException(Fail);
    }
}
