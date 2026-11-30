namespace AskVest.Modules.MarketData.Contracts;

public sealed record MarketDataPrice(
    string InstrumentId,
    decimal? Price,
    string? Currency,
    DateTimeOffset? AsOf,
    long AgeSeconds,
    string Session,
    string Label,
    bool UsableForExecution,
    string Source,
    decimal? PreviousClose)
{
    public decimal? DailyChange => Price is { } price && PreviousClose is { } previous
        ? price - previous
        : null;

    public decimal? DailyChangePercent => Price is { } price && PreviousClose is { } previous && previous != 0m
        ? Math.Round((price - previous) * 100m / previous, 4, MidpointRounding.AwayFromZero)
        : null;
}
