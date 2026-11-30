namespace AskVest.Modules.MarketData.Contracts;

/// <summary>
/// Read-side seam for the caller's watchlist so discovery surfaces can mark
/// watched instruments in one query. The Portfolio module provides the real
/// implementation; the default returns an empty set.
/// </summary>
public interface IWatchlistDirectory
{
    Task<IReadOnlySet<string>> GetWatchedInstrumentIdsAsync(
        Guid userId,
        CancellationToken cancellationToken = default);
}
