namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// One watchlist row with the instrument's catalog fields, its latest market
/// data projection and a sparkline of recent closes. A delisted or unpriced
/// instrument still appears with label <c>unavailable</c>.
/// </summary>
public sealed record WatchlistEntry(
    string InstrumentId,
    string Symbol,
    string Name,
    string Status,
    decimal? Price,
    string? Currency,
    string Label,
    string? Session,
    bool UsableForExecution,
    decimal? DailyChange,
    decimal? DailyChangePercent,
    IReadOnlyList<decimal> Sparkline,
    DateTimeOffset AddedAt);

/// <summary>
/// One page of watchlist rows in added order with an opaque continuation
/// cursor.
/// </summary>
public sealed record WatchlistPage(
    IReadOnlyList<WatchlistEntry> Items,
    string? NextCursor,
    bool HasMore);
