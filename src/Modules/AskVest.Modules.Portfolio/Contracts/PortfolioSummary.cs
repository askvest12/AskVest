namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// The portfolio home-card summary. All money fields are in
/// <see cref="Currency"/>; stored values are USD and convert at read time.
/// </summary>
public sealed record PortfolioSummary(
    string Book,
    DateTimeOffset AsOf,
    string Currency,
    decimal Balance,
    bool IncludesCash,
    bool Empty,
    bool Partial,
    PortfolioSummaryChange? TodayChange,
    decimal TotalInvested,
    decimal CurrentValue,
    decimal CashValue,
    decimal UnrealizedGain,
    decimal? UnrealizedGainPercent,
    decimal RealizedGain,
    IReadOnlyList<string> Flags);

public sealed record PortfolioSummaryChange(decimal Amount, decimal? Percent);
