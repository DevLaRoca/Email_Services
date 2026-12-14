using Mail.Api.Storage;

namespace Mail.Test.Sending;

public sealed class FakeReportFileSource : IReportFileSource
{
    public Dictionary<string, byte[]> Reports { get; } = [];

    public bool Unavailable { get; set; }

    public Task<ReportFile?> OpenAsync(string renderId, string sourceApp, CancellationToken ct)
    {
        if (Unavailable)
        {
            throw new ReportSourceUnavailableException("csd-reports no responde");
        }

        return Task.FromResult(Reports.TryGetValue(renderId, out var bytes)
            ? new ReportFile(new MemoryStream(bytes), "application/pdf")
            : null);
    }
}
