using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.MarketData.Contracts;
using AskVest.Modules.Practice.Domain;
using AskVest.Modules.Practice.Persistence;
using AskVest.Modules.Practice.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Practice.Services;

/// <summary>
/// Positions are derived, never stored: ledger practice balances mapped back to
/// instruments through practice_instruments, priced by the market data contract.
/// Cost basis replays the caller's filled orders under weighted average cost,
/// scoped to the current reset epoch.
/// </summary>
internal sealed class PracticePositionService(
    PracticeDbContext db,
    ILedger ledger,
    IMarketData marketData,
    ICatalog catalog)
{
    private const string CashAsset = "USD";

    public async Task<Result<PracticePositions>> GetAsync(Guid userId, CancellationToken cancellationToken)
    {
        var balances = await ledger.GetBalancesAsync(userId, Book.Practice, cancellationToken);
        if (balances.IsFailure)
        {
            return Result.Failure<PracticePositions>(balances.Error!);
        }

        var cash = balances.Value
            .FirstOrDefault(balance => balance.AssetCode == CashAsset)?.Available ?? 0m;
        var assetBalances = balances.Value
            .Where(balance => balance.AssetCode != CashAsset && (balance.Available != 0m || balance.Held != 0m))
            .ToList();
        if (assetBalances.Count == 0)
        {
            return Result.Success(new PracticePositions(cash, []));
        }

        var assetCodes = assetBalances.Select(balance => balance.AssetCode).ToList();
        var mappings = await db.PracticeInstruments.AsNoTracking()
            .Where(row => assetCodes.Contains(row.AssetCode))
            .ToDictionaryAsync(row => row.AssetCode, row => row.InstrumentId, StringComparer.Ordinal, cancellationToken);

        var items = new List<PracticePositionItem>();
        var priced = new List<(PracticePositionItem Item, string InstrumentId)>();
        foreach (var balance in assetBalances)
        {
            if (!mappings.TryGetValue(balance.AssetCode, out var instrumentId))
            {
                continue;
            }

            var instrument = await catalog.FindInstrumentAsync(instrumentId, cancellationToken);
            priced.Add((new PracticePositionItem(
                instrumentId,
                instrument?.Symbol ?? instrumentId,
                instrument?.Name ?? instrumentId,
                balance.Available,
                balance.Held,
                null,
                null,
                null,
                null,
                null,
                null,
                null,
                0m,
                [],
                false,
                null,
                null), instrumentId));
        }

        if (priced.Count == 0)
        {
            return Result.Success(new PracticePositions(cash, []));
        }

        var instrumentIds = priced.Select(entry => entry.InstrumentId).ToList();
        var disclosures = await catalog.ListInstrumentDisclosuresAsync(instrumentIds, cancellationToken);
        var prices = await marketData.GetLatestPricesAsync(instrumentIds, cancellationToken);
        var priceByInstrument = prices.ToDictionary(price => price.InstrumentId, StringComparer.Ordinal);
        var costStates = await LoadCostStatesAsync(userId, cancellationToken);
        var sparklines = await marketData.GetSparklinesAsync(
            instrumentIds, cancellationToken: cancellationToken);

        foreach (var (item, instrumentId) in priced)
        {
            var price = priceByInstrument.GetValueOrDefault(instrumentId);
            var marketValue = price?.Price is { } latestPrice
                ? PracticeRounding.RoundDisplay((item.AvailableQuantity + item.HeldQuantity) * latestPrice)
                : (decimal?)null;
            var state = costStates.GetValueOrDefault(instrumentId);
            decimal? averageCost = state is { Quantity: > 0m }
                ? PracticeRounding.RoundMoney(state.TotalCost / state.Quantity)
                : null;
            decimal? unrealized = price?.Price is { } currentPrice && state is not null
                ? PracticeRounding.RoundMoney(
                    (item.AvailableQuantity + item.HeldQuantity) * currentPrice - state.TotalCost)
                : null;
            decimal? unrealizedPercent = unrealized is { } gain && state is { TotalCost: > 0m }
                ? PracticeRounding.RoundMoney(gain / state.TotalCost * 100m)
                : null;
            items.Add(item with
            {
                Price = price?.Price,
                PriceLabel = price?.Label,
                MarketValue = marketValue,
                AverageCost = averageCost,
                CostBasis = state?.TotalCost,
                UnrealizedGain = unrealized,
                UnrealizedGainPercent = unrealizedPercent,
                RealizedGain = state?.RealizedGain ?? 0m,
                Sparkline = sparklines.GetValueOrDefault(instrumentId) ?? [],
                Tokenized = disclosures.GetValueOrDefault(instrumentId)?.Tokenized ?? false,
                IssuerTermsLink = disclosures.GetValueOrDefault(instrumentId) is { IssuerLegalDocumentLinks.Count: > 0 } disclosure
                    ? disclosure.IssuerLegalDocumentLinks[0]
                    : null,
                DisclosureLink = disclosures.GetValueOrDefault(instrumentId)?.DisclosureDocumentLink,
            });
        }

        return Result.Success(new PracticePositions(cash, items));
    }

    private async Task<Dictionary<string, PracticeCostBasis.PracticeCostState>> LoadCostStatesAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var lastReset = await db.PracticeEvents.AsNoTracking()
            .Where(practiceEvent => practiceEvent.UserId == userId
                && practiceEvent.EventType == PracticeEventType.AccountReset)
            .MaxAsync(practiceEvent => (DateTimeOffset?)practiceEvent.OccurredAt, cancellationToken);
        var orders = await db.PracticeOrders.AsNoTracking()
            .Where(order => order.UserId == userId
                && order.State == PracticeOrderState.Filled
                && (lastReset == null || order.CreatedAt > lastReset))
            .OrderBy(order => order.CreatedAt)
            .ThenBy(order => order.Id)
            .ToListAsync(cancellationToken);

        var states = new Dictionary<string, PracticeCostBasis.PracticeCostState>(StringComparer.Ordinal);
        foreach (var group in orders.GroupBy(order => order.InstrumentId, StringComparer.Ordinal))
        {
            states[group.Key] = PracticeCostBasis.Replay(group);
        }

        return states;
    }
}
