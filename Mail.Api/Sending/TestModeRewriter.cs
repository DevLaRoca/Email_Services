using System.Text.Encodings.Web;
using Mail.Api.Domain;

namespace Mail.Api.Sending;

public static class TestModeRewriter
{
    private const string Prefix = "[PRUEBA] ";

    /// Si options.RedirectTo está vacío → devuelve la entrada sin cambios y Active=false.
    public static TestModeResult Apply(TestModeOptions options, string environmentName, string subject,
        IReadOnlyList<(string Address, RecipientKind Kind)> recipients)
    {
        var redirect = options.RedirectTo
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Take(Math.Max(1, options.MaxRecipients))
            .ToList();
        if (redirect.Count == 0)
        {
            return new TestModeResult(false, subject, recipients, null);
        }

        var newSubject = subject.StartsWith(Prefix, StringComparison.Ordinal) ? subject : Prefix + subject;
        var encoder = HtmlEncoder.Default;
        string Join(RecipientKind kind) => encoder.Encode(string.Join(", ", recipients.Where(r => r.Kind == kind).Select(r => r.Address)));
        var note = $"<div style=\"border:2px solid #d9534f;background:#fff3cd;padding:8px;margin-bottom:12px;font-family:Arial,sans-serif\">"
            + $"<strong>CORREO DE PRUEBA — ambiente {encoder.Encode(environmentName)}</strong><br>"
            + $"Destinatarios originales — Para: {Join(RecipientKind.To)}; CC: {Join(RecipientKind.Cc)}; CCO: {Join(RecipientKind.Bcc)}</div>";
        return new TestModeResult(true, newSubject, redirect.Select(a => (a, RecipientKind.To)).ToList(), note);
    }
}

public sealed record TestModeResult(bool Active, string Subject,
    IReadOnlyList<(string Address, RecipientKind Kind)> SendTo, string? OriginalRecipientsNote);
