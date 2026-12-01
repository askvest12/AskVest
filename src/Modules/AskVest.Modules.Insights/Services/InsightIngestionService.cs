using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Insights.Domain;
using AskVest.Modules.Insights.Persistence;
using AskVest.Modules.Insights.Persistence.Entities;
using AskVest.Modules.Insights.Source;
using AskVest.Modules.MarketData.Contracts;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace AskVest.Modules.Insights.Services;

/// <summary>
/// Fetches source items, validates them, resolves ticker symbols to catalog
/// instruments, computes price-move percentages from market data and stores
/// deduplicated published insights. Invalid items are skipped and logged,
/// never stored half-formed.
/// </summary>
internal sealed class InsightIngestionService(
    InsightsDbContext db,
    IInsightSource source,
    ICatalog catalog,
    IMarketData marketData,
    TimeProvider timeProvider,
    ILogger<InsightIngestionService> logger)
{
    public async Task<int> IngestAsync(CancellationToken cancellationToken)
    {
        var items = await source.FetchAsync(cancellationToken);
        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var symbolToId = instruments
            .GroupBy(instrument => instrument.Symbol, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First().Id, StringComparer.OrdinalIgnoreCase);

        var existing = (await db.Insights
                .ToListAsync(cancellationToken))
            .ToDictionary(insight => insight.SourceRef, StringComparer.Ordinal);
        var existingKeys = (await db.Insights.AsNoTracking()
                .Select(insight => insight.HeadlineKey)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var now = timeProvider.GetUtcNow();
        var added = 0;
        foreach (var item in items)
        {
            if (!InsightText.Kinds.Contains(item.Kind)
                || item.Label is not ("fact" or "interpretation")
                || string.IsNullOrWhiteSpace(item.Headline)
                || string.IsNullOrWhiteSpace(item.Summary)
                || string.IsNullOrWhiteSpace(item.SourceName)
                || string.IsNullOrWhiteSpace(item.SourceRef)
                || (item.Label == "fact" && string.IsNullOrWhiteSpace(item.SourceLink)))
            {
                logger.LogWarning("Insights ingestion skipped an invalid source item.");
                continue;
            }

            var instrumentIds = ResolveInstrumentIds(item, symbolToId);

            if (existing.TryGetValue(item.SourceRef, out var stored))
            {
                // A repeat fetch may resolve symbols that were missing earlier
                // (for example when the catalog was still empty at first run).
                if (stored.InstrumentIds.Count == 0 && instrumentIds.Count > 0)
                {
                    stored.InstrumentIds = instrumentIds;
                    stored.UpdatedAt = now;
                    added++;
                }

                continue;
            }

            var headlineKey = InsightText.HeadlineKey(item.Headline);
            if (existingKeys.Contains(headlineKey))
            {
                continue;
            }

            decimal? percentMove = null;
            if (item.Kind == "price_move" && instrumentIds.Count > 0)
            {
                var price = await marketData.GetLatestPriceAsync(instrumentIds[0], cancellationToken);
                percentMove = price.DailyChangePercent;
            }

            var insight = new Insight
            {
                Id = Guid.CreateVersion7(),
                Kind = item.Kind,
                Label = item.Label,
                Headline = item.Headline.Trim(),
                HeadlineKey = headlineKey,
                Summary = item.Summary.Trim(),
                ImageLink = string.IsNullOrWhiteSpace(item.ImageLink) ? null : item.ImageLink.Trim(),
                SourceName = item.SourceName.Trim(),
                SourceLink = string.IsNullOrWhiteSpace(item.SourceLink) ? null : item.SourceLink.Trim(),
                SourceRef = item.SourceRef.Trim(),
                PercentMove = percentMove,
                InstrumentIds = instrumentIds,
                Status = "published",
                PublishedAt = item.PublishedAt,
                CreatedAt = now,
                UpdatedAt = now,
            };
            db.Insights.Add(insight);
            existing[item.SourceRef] = insight;
            existingKeys.Add(headlineKey);
            added++;
        }

        if (added > 0)
        {
            await db.SaveChangesAsync(cancellationToken);
            logger.LogInformation("Insights ingestion stored items.");
        }

        return added;
    }

    private static List<string> ResolveInstrumentIds(
        InsightSourceItem item, Dictionary<string, string> symbolToId)
        => item.Symbols
            .Select(symbol => symbolToId.GetValueOrDefault(symbol))
            .Where(id => id is not null)
            .Cast<string>()
            .Distinct(StringComparer.Ordinal)
            .ToList();
}
