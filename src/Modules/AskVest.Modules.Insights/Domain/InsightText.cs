using System.Globalization;
using System.Text;

namespace AskVest.Modules.Insights.Domain;

internal static class InsightText
{
    public static readonly IReadOnlySet<string> Kinds = new HashSet<string>(StringComparer.Ordinal)
    {
        "earnings", "price_move", "dividend", "other",
    };

    public static string HeadlineKey(string headline)
    {
        var builder = new StringBuilder(headline.Length);
        foreach (var character in headline.Trim().ToLowerInvariant())
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(character);
            }
        }

        return builder.ToString();
    }

    public static string FormatPercent(decimal? percent)
        => percent is { } value
            ? value.ToString("0.####", CultureInfo.InvariantCulture)
            : string.Empty;
}
