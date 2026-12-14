using Mail.Api.Http;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace Mail.Api.Emails;

public static partial class TemplateRenderer
{
    [GeneratedRegex(@"\{\{\s*([A-Za-z0-9_]+)\s*\}\}")]
    private static partial Regex Placeholder();

    public static string Render(string template, IReadOnlyDictionary<string, string?>? data, bool htmlEncode = true)
    {
        var values = new Dictionary<string, string?>(StringComparer.OrdinalIgnoreCase);
        if (data is not null)
        {
            foreach (var (key, value) in data)
            {
                values[key] = value;
            }
        }

        var missing = new List<string>();
        var result = Placeholder().Replace(template, match =>
        {
            var key = match.Groups[1].Value;
            if (!values.TryGetValue(key, out var value) || value is null)
            {
                if (!missing.Contains(key, StringComparer.OrdinalIgnoreCase))
                {
                    missing.Add(key);
                }

                return match.Value;
            }

            return htmlEncode ? HtmlEncoder.Default.Encode(value) : value;
        });

        if (missing.Count > 0)
        {
            throw new MailApiException(
                StatusCodes.Status400BadRequest,
                EmailCodes.TemplateDataMissing,
                "Faltan datos para la plantilla",
                new Dictionary<string, object?> { ["missingKeys"] = missing });
        }

        return result;
    }
}
