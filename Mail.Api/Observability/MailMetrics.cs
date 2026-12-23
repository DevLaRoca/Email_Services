using System.Diagnostics.Metrics;
using Mail.Api.Domain;

namespace Mail.Api.Observability;

public sealed class MailMetrics : IDisposable
{
    public const string MeterName = "mail-services";

    private static readonly QueueSnapshot Empty = new(Enum.GetValues<EmailPriority>().ToDictionary(p => p, _ => 0), 0);

    private readonly Meter meter;
    private readonly Counter<long> enqueued;
    private readonly Counter<long> sent;
    private readonly Counter<long> failed;
    private readonly Histogram<int> sendDuration;
    private readonly Histogram<double> attachmentFetch;
    private readonly Counter<long> attachmentFetchErrors;
    private QueueSnapshot snapshot = Empty;

    public MailMetrics(IMeterFactory meterFactory)
    {
        meter = meterFactory.Create(MeterName);
        enqueued = meter.CreateCounter<long>("mail_enqueued");
        sent = meter.CreateCounter<long>("mail_sent");
        failed = meter.CreateCounter<long>("mail_failed");
        sendDuration = meter.CreateHistogram<int>("mail_send_duration_ms");
        attachmentFetch = meter.CreateHistogram<double>("mail_attachment_fetch_seconds");
        attachmentFetchErrors = meter.CreateCounter<long>("mail_attachment_fetch_errors_total");
        meter.CreateObservableGauge("mail_queue_pending", ObservePending);
        meter.CreateObservableGauge("mail_queue_oldest_seconds", () => Volatile.Read(ref snapshot).OldestPendingSeconds);
    }

    public void Enqueued(string sourceApp) => enqueued.Add(1, new KeyValuePair<string, object?>("sourceApp", sourceApp));

    public void Sent(string sourceApp) => sent.Add(1, new KeyValuePair<string, object?>("sourceApp", sourceApp));

    public void Failed(string sourceApp, string errorCode) => failed.Add(
        1, new KeyValuePair<string, object?>("sourceApp", sourceApp), new KeyValuePair<string, object?>("errorCode", errorCode));

    public void SendDuration(int elapsedMs) => sendDuration.Record(elapsedMs);

    public void AttachmentFetch(double seconds) => attachmentFetch.Record(seconds);

    public void AttachmentFetchError(string code) => attachmentFetchErrors.Add(1, new KeyValuePair<string, object?>("code", code));

    public void SetQueue(QueueSnapshot value) => Volatile.Write(ref snapshot, value);

    public void Dispose() => meter.Dispose();

    private IEnumerable<Measurement<int>> ObservePending()
    {
        var current = Volatile.Read(ref snapshot);
        foreach (var priority in Enum.GetValues<EmailPriority>())
        {
            yield return new Measurement<int>(
                current.PendingByPriority.GetValueOrDefault(priority),
                new KeyValuePair<string, object?>("priority", priority.ToString()));
        }
    }
}
