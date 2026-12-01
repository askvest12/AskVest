namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// Ordered portfolio value points for one range plus the contribution-adjusted
/// change across it. Points are in <see cref="Currency"/>.
/// </summary>
public sealed record PortfolioPerformance(
    string Book,
    string Range,
    DateTimeOffset AsOf,
    string Currency,
    IReadOnlyList<PortfolioPerformancePoint> Points,
    PortfolioPerformanceChange? Change,
    bool PartialHistory,
    DateTimeOffset? HistoryFrom,
    bool Empty,
    IReadOnlyList<string> Flags);

public sealed record PortfolioPerformancePoint(DateTimeOffset At, decimal Value);

public sealed record PortfolioPerformanceChange(decimal Amount, decimal? Percent);
