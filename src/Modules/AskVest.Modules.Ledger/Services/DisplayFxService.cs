using AskVest.Modules.Ledger.Configuration;
using AskVest.Modules.Ledger.Contracts;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Ledger.Services;

internal sealed class DisplayFxService(IOptions<DisplayFxOptions> options) : IDisplayFx
{
    public bool TryGetRate(string from, string to, out decimal rate)
    {
        rate = 0m;
        var source = from.Trim().ToUpperInvariant();
        var target = to.Trim().ToUpperInvariant();
        if (source.Length == 0 || target.Length == 0)
        {
            return false;
        }

        if (source == target)
        {
            rate = 1m;
            return true;
        }

        foreach (var (pair, value) in options.Value.Rates)
        {
            var parts = pair.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length == 2
                && string.Equals(parts[0], source, StringComparison.OrdinalIgnoreCase)
                && string.Equals(parts[1], target, StringComparison.OrdinalIgnoreCase)
                && value > 0m)
            {
                rate = value;
                return true;
            }
        }

        return false;
    }

    public IReadOnlyList<DisplayFxRate> GetRates()
    {
        var currencies = new HashSet<string>(StringComparer.Ordinal);
        var rates = new List<DisplayFxRate>();
        foreach (var (pair, rate) in options.Value.Rates.OrderBy(entry => entry.Key, StringComparer.Ordinal))
        {
            var parts = pair.Split('_', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length != 2 || parts[0].Length != 3 || parts[1].Length != 3 || rate <= 0m)
            {
                continue;
            }

            var from = parts[0].ToUpperInvariant();
            var to = parts[1].ToUpperInvariant();
            rates.Add(new DisplayFxRate(from, to, rate));
            currencies.Add(from);
            currencies.Add(to);
        }

        foreach (var currency in currencies.Order(StringComparer.Ordinal))
        {
            rates.Add(new DisplayFxRate(currency, currency, 1m));
        }

        return rates;
    }
}

public sealed record DisplayFxRate(string From, string To, decimal Rate);
