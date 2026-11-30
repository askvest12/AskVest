namespace AskVest.Modules.Ledger.Configuration;

/// <summary>
/// Display-only FX rates for converting stored balances into the profile's
/// base currency. Stored money never changes currency; these rates only feed
/// presentation. Keys are "FROM_TO" ISO codes, values are units of TO per
/// one unit of FROM.
/// </summary>
public sealed class DisplayFxOptions
{
    public const string SectionName = "DisplayFx";

    public Dictionary<string, decimal> Rates { get; } = new(StringComparer.OrdinalIgnoreCase);
}
