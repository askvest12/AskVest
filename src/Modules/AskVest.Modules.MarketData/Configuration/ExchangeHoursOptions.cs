using System.Collections.ObjectModel;

namespace AskVest.Modules.MarketData.Configuration;

/// <summary>
/// Weekly trading session for one exchange in its own time zone. Days uses
/// ISO day numbers (1 = Monday through 7 = Sunday).
/// </summary>
public sealed class ExchangeHoursOptions
{
    public string TimeZone { get; set; } = "";

    public string Open { get; set; } = "";

    public string Close { get; set; } = "";

    public Collection<int> Days { get; } = [];
}
