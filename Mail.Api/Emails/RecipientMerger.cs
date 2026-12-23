using System.Net.Mail;
using Mail.Api.Domain;

namespace Mail.Api.Emails;

public static class RecipientMerger
{
    private const int MaxAddressLength = 320;

    public static RecipientSet Merge(
        IEnumerable<string>? to, IEnumerable<string>? cc, IEnumerable<string>? bcc,
        string? templateTo, string? templateCc, string? templateBcc)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var invalidSeen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var valid = new List<(string Address, RecipientKind Kind)>();
        var invalid = new List<string>();
        var anyInput = false;

        void Add(IEnumerable<string?>? sources, RecipientKind kind)
        {
            if (sources is null)
            {
                return;
            }

            foreach (var source in sources)
            {
                if (string.IsNullOrWhiteSpace(source))
                {
                    continue;
                }

                foreach (var part in source.Split([';', ','], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    anyInput = true;
                    if (IsValid(part))
                    {
                        if (seen.Add(part))
                        {
                            valid.Add((part, kind));
                        }
                    }
                    else if (invalidSeen.Add(part))
                    {
                        invalid.Add(part);
                    }
                }
            }
        }

        Add(to, RecipientKind.To);
        Add([templateTo], RecipientKind.To);
        Add(cc, RecipientKind.Cc);
        Add([templateCc], RecipientKind.Cc);
        Add(bcc, RecipientKind.Bcc);
        Add([templateBcc], RecipientKind.Bcc);

        return new RecipientSet(valid, invalid, anyInput);
    }

    private static bool IsValid(string value) =>
        value.Length <= MaxAddressLength
        && MailAddress.TryCreate(value, out var address)
        && address.Address == value;
}

public sealed record RecipientSet(
    IReadOnlyList<(string Address, RecipientKind Kind)> Valid, IReadOnlyList<string> Invalid, bool AnyInput);
