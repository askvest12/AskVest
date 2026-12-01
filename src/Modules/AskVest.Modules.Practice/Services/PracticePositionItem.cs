namespace AskVest.Modules.Practice.Services;

internal sealed record PracticePositionItem(
    string InstrumentId,
    string Symbol,
    string Name,
    decimal AvailableQuantity,
    decimal HeldQuantity,
    decimal? Price,
    string? PriceLabel,
    decimal? MarketValue,
    decimal? AverageCost,
    decimal? CostBasis,
    decimal? UnrealizedGain,
    decimal? UnrealizedGainPercent,
    decimal RealizedGain,
    IReadOnlyList<decimal> Sparkline,
    bool Tokenized,
    string? IssuerTermsLink,
    string? DisclosureLink);

internal sealed record PracticePositions(
    decimal Cash,
    IReadOnlyList<PracticePositionItem> Items);
