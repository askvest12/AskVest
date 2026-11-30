using AskVest.Modules.MarketData.Contracts;
using AskVest.Modules.Portfolio.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// Answers MarketData's watched-flag queries from the watchlist table in one
/// query per request.
/// </summary>
internal sealed class WatchlistDirectory(PortfolioDbContext db) : IWatchlistDirectory
{
    public async Task<IReadOnlySet<string>> GetWatchedInstrumentIdsAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var ids = await db.WatchlistItems.AsNoTracking()
            .Where(item => item.UserId == userId)
            .Select(item => item.InstrumentId)
            .Distinct()
            .ToListAsync(cancellationToken);
        return ids.ToHashSet(StringComparer.Ordinal);
    }
}
