using AskVest.Modules.MarketData.Contracts;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// Default watchlist directory used when the Portfolio module is not
/// registered; every instrument reports as unwatched.
/// </summary>
internal sealed class EmptyWatchlistDirectory : IWatchlistDirectory
{
    public Task<IReadOnlySet<string>> GetWatchedInstrumentIdsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlySet<string>>(new HashSet<string>(StringComparer.Ordinal));
}
