namespace AskVest.Modules.Ledger.Contracts;

/// <summary>
/// Display-only FX conversion for presentation. Rates come from
/// configuration; a missing pair means the conversion is unsupported.
/// </summary>
public interface IDisplayFx
{
    bool TryGetRate(string from, string to, out decimal rate);
}
