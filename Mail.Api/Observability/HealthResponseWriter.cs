using System.Reflection;
using System.Text.Json;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Mail.Api.Observability;

public static class HealthResponseWriter
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private static readonly string Version = ReadVersion();

    public static Task WriteAsync(HttpContext context, HealthReport report)
    {
        var checks = new Dictionary<string, object>();
        foreach (var (name, entry) in report.Entries)
        {
            var item = new Dictionary<string, object>
            {
                ["status"] = entry.Status.ToString(),
                ["ms"] = entry.Data.TryGetValue("ms", out var ms) ? ms : (long)entry.Duration.TotalMilliseconds,
            };
            if (entry.Status != HealthStatus.Healthy && entry.Data.TryGetValue("error", out var error))
            {
                item["error"] = error;
            }

            if (entry.Data.TryGetValue("oldestPendingSeconds", out var oldest))
            {
                item["oldestPendingSeconds"] = oldest;
            }

            checks[name] = item;
        }

        context.Response.ContentType = "application/json";
        return JsonSerializer.SerializeAsync(
            context.Response.Body,
            new Dictionary<string, object> { ["status"] = report.Status.ToString(), ["checks"] = checks, ["version"] = Version },
            Json,
            context.RequestAborted);
    }

    private static string ReadVersion()
    {
        var info = typeof(HealthResponseWriter).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion;
        if (string.IsNullOrEmpty(info))
        {
            return "0.0.0";
        }

        var plus = info.IndexOf('+', StringComparison.Ordinal);
        return plus >= 0 ? info[..plus] : info;
    }
}
