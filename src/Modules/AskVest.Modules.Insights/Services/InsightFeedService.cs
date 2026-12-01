using AskVest.Modules.Insights.Configuration;
using AskVest.Modules.Insights.Domain;
using AskVest.Modules.Insights.Persistence;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Contracts;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Insights.Services;

/// <summary>
/// Cursor-paginated feed over published insights. Personalized mode boosts
/// items linked to the caller's real-book holdings and watchlist symbols;
/// ordering stays deterministic so a cursor never repeats or skips an item.
/// </summary>
internal sealed class InsightFeedService(
    InsightsDbContext db,
    IPortfolio portfolio,
    IOptions<InsightsOptions> options)
{
    public const string Disclaimer =
        "Insights are sourced market information and labelled opinion. They are not investment advice.";

    public async Task<Result<InsightFeedPage>> GetFeedAsync(
        Guid userId,
        string? kind,
        string? instrumentId,
        bool personalized,
        string? cursor,
        int? limit,
        CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(limit ?? options.Value.FeedPageSize, 1, options.Value.MaxFeedPageSize);
        var query = db.Insights.AsNoTracking().Where(insight => insight.Status == "published");
        if (!string.IsNullOrWhiteSpace(kind) && InsightText.Kinds.Contains(kind))
        {
            query = query.Where(insight => insight.Kind == kind);
        }

        if (!string.IsNullOrWhiteSpace(instrumentId))
        {
            query = query.Where(insight => insight.InstrumentIds.Contains(instrumentId));
        }

        var candidates = await query
            .OrderByDescending(insight => insight.PublishedAt)
            .ThenByDescending(insight => insight.Id)
            .Take(1000)
            .ToListAsync(cancellationToken);

        HashSet<string>? boosted = null;
        if (personalized)
        {
            boosted = await BoostedInstrumentIdsAsync(userId, cancellationToken);
        }

        var ordered = candidates
            .Select(insight => (Insight: insight, Boosted: boosted is not null
                && insight.InstrumentIds.Any(boosted.Contains)))
            .OrderByDescending(row => row.Boosted)
            .ThenByDescending(row => row.Insight.PublishedAt)
            .ThenByDescending(row => row.Insight.Id)
            .ToList();

        var start = 0;
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var decoded = CursorCodec.TryDecode(cursor, out var payload) && payload is not null
                ? payload.Split('|', 2)
                : null;
            if (decoded is null || decoded.Length != 2
                || !Guid.TryParse(decoded[1], out var cursorId)
                || !DateTimeOffset.TryParse(decoded[0], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var cursorAt))
            {
                return Result.Failure<InsightFeedPage>(new Error(
                    ErrorCodes.ValidationFailed, "The cursor is not valid.", ErrorType.Validation));
            }

            var index = ordered.FindIndex(row =>
                row.Insight.Id == cursorId
                && row.Insight.PublishedAt == cursorAt);
            start = index >= 0 ? index + 1 : ordered.Count;
        }

        var page = ordered.Skip(start).Take(pageSize + 1).ToList();
        var hasMore = page.Count > pageSize;
        if (hasMore)
        {
            page.RemoveAt(page.Count - 1);
        }

        var nextCursor = hasMore && page.Count > 0
            ? CursorCodec.Encode(
                $"{page[^1].Insight.PublishedAt:O}|{page[^1].Insight.Id}")
            : null;

        return Result.Success(new InsightFeedPage(
            Disclaimer,
            page.Select(row => InsightFeedItem.From(row.Insight, row.Boosted)).ToList(),
            nextCursor,
            hasMore));
    }

    public async Task<InsightFeedItem?> GetItemAsync(Guid insightId, CancellationToken cancellationToken)
    {
        var insight = await db.Insights.AsNoTracking()
            .FirstOrDefaultAsync(candidate => candidate.Id == insightId
                && candidate.Status == "published", cancellationToken);
        return insight is null ? null : InsightFeedItem.From(insight, false);
    }

    private async Task<HashSet<string>> BoostedInstrumentIdsAsync(Guid userId, CancellationToken cancellationToken)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var portfolioResult = await portfolio.GetPortfolioAsync(userId, Book.Real, cancellationToken);
        if (portfolioResult.IsSuccess)
        {
            foreach (var holding in portfolioResult.Value.Holdings)
            {
                ids.Add(holding.InstrumentId);
            }
        }

        foreach (var entry in await portfolio.GetWatchlistAsync(userId, cancellationToken))
        {
            ids.Add(entry.InstrumentId);
        }

        return ids;
    }
}
