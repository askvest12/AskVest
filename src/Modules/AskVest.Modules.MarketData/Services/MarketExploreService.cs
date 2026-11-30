using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.MarketData.Configuration;
using AskVest.Modules.MarketData.Contracts;
using AskVest.SharedKernel;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// Read-side discovery surfaces: ranked search, popular, explore, categories,
/// top movers and exchange status. Every price shown comes from the same
/// latest-price projection as the quote endpoints.
/// </summary>
internal sealed class MarketExploreService(
    ICatalog catalog,
    MarketDataQueryService queries,
    IWatchlistDirectory watchlist,
    IOptions<MarketDataOptions> options,
    TimeProvider timeProvider)
{
    public const int DefaultLimit = 20;
    public const int MaxLimit = 50;

    public async Task<Result<IReadOnlyList<SearchItem>>> SearchAsync(
        string query,
        int limit,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var term = query.Trim();
        if (term.Length == 0 || term.Length > 100)
        {
            return Invalid<IReadOnlyList<SearchItem>>("q", "The search query is required.");
        }

        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var tokenized = await catalog.ListTokenizedInstrumentIdsAsync(cancellationToken);
        var ranked = instruments
            .Select(instrument => new { Instrument = instrument, Rank = Rank(instrument, term) })
            .Where(entry => entry.Rank is not null)
            .OrderBy(entry => entry.Rank)
            .ThenBy(entry => entry.Instrument.Symbol, StringComparer.Ordinal)
            .ThenBy(entry => entry.Instrument.Id, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, MaxLimit))
            .Select(entry => entry.Instrument)
            .ToList();
        if (ranked.Count == 0)
        {
            return Result.Success<IReadOnlyList<SearchItem>>([]);
        }

        var prices = await PriceMapAsync(ranked.Select(i => i.Id).ToList(), cancellationToken);
        var watched = await watchlist.GetWatchedInstrumentIdsAsync(userId, cancellationToken);
        var items = ranked
            .Select(instrument => new SearchItem(
                instrument.Id,
                instrument.Symbol,
                instrument.Name,
                instrument.Kind,
                instrument.ListingExchange,
                instrument.CountryOfListing,
                instrument.QuoteCurrency,
                instrument.Sector,
                instrument.LogoLink,
                tokenized.Contains(instrument.Id),
                watched.Contains(instrument.Id),
                prices.GetValueOrDefault(instrument.Id)))
            .ToList();
        return Result.Success<IReadOnlyList<SearchItem>>(items);
    }

    public async Task<IReadOnlyList<ExploreItem>> GetPopularAsync(
        int limit,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var wanted = options.Value.Popular;
        if (wanted.Count == 0)
        {
            return [];
        }

        var instruments = (await catalog.ListActiveInstrumentsAsync(cancellationToken))
            .ToDictionary(i => i.Id, StringComparer.Ordinal);
        var ordered = wanted
            .Where(instruments.ContainsKey)
            .Take(Math.Clamp(limit, 1, MaxLimit))
            .Select(id => instruments[id])
            .ToList();
        var prices = await PriceMapAsync(ordered.Select(i => i.Id).ToList(), cancellationToken);
        var watched = await watchlist.GetWatchedInstrumentIdsAsync(userId, cancellationToken);
        return ordered
            .Select(instrument => ToExploreItem(
                instrument, prices.GetValueOrDefault(instrument.Id), tokenized: null, watched))
            .ToList();
    }

    public async Task<Result<ExplorePage>> ExploreAsync(
        string? kind,
        string? sector,
        string? tokenized,
        string? cursor,
        int limit,
        Guid userId,
        CancellationToken cancellationToken)
    {
        bool? tokenizedOnly = tokenized?.Trim().ToLowerInvariant() switch
        {
            null or "" => null,
            "true" => true,
            "false" => false,
            _ => null,
        };
        if (tokenized is not null && tokenized.Trim().Length > 0 && tokenizedOnly is null)
        {
            return Invalid<ExplorePage>("tokenized", "tokenized must be 'true' or 'false'.");
        }

        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var filtered = instruments
            .Where(i => kind is null || string.Equals(i.Kind, kind, StringComparison.OrdinalIgnoreCase))
            .Where(i => sector is null || string.Equals(i.Sector, sector, StringComparison.OrdinalIgnoreCase))
            .OrderBy(i => i.Symbol, StringComparer.Ordinal)
            .ThenBy(i => i.Id, StringComparer.Ordinal)
            .ToList();

        IReadOnlySet<string>? tokenizedIds = null;
        if (tokenizedOnly is not null)
        {
            tokenizedIds = await catalog.ListTokenizedInstrumentIdsAsync(cancellationToken);
            filtered = filtered
                .Where(i => tokenizedIds.Contains(i.Id) == tokenizedOnly.Value)
                .ToList();
        }

        var hasCursor = TryDecodeCursor(cursor, out var cursorSymbol, out var cursorId);
        var page = filtered
            .Where(i => !hasCursor
                || string.CompareOrdinal(i.Symbol, cursorSymbol) > 0
                || (string.Equals(i.Symbol, cursorSymbol, StringComparison.Ordinal)
                    && string.CompareOrdinal(i.Id, cursorId) > 0))
            .Take(Math.Clamp(limit, 1, MaxLimit) + 1)
            .ToList();
        var hasMore = page.Count > Math.Clamp(limit, 1, MaxLimit);
        if (hasMore)
        {
            page.RemoveAt(page.Count - 1);
        }

        var prices = await PriceMapAsync(page.Select(i => i.Id).ToList(), cancellationToken);
        var watched = await watchlist.GetWatchedInstrumentIdsAsync(userId, cancellationToken);
        var items = page
            .Select(i => ToExploreItem(i, prices.GetValueOrDefault(i.Id), tokenizedIds, watched))
            .ToList();
        var nextCursor = hasMore && page.Count > 0
            ? CursorCodec.Encode($"{page[^1].Symbol}|{page[^1].Id}")
            : null;
        return Result.Success(new ExplorePage(items, nextCursor, hasMore));
    }

    public async Task<ExploreCategories> GetCategoriesAsync(CancellationToken cancellationToken)
    {
        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var kinds = instruments
            .GroupBy(i => i.Kind, StringComparer.Ordinal)
            .Select(g => new CategoryCount(g.Key, g.Count()))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        var sectors = instruments
            .Where(i => !string.IsNullOrWhiteSpace(i.Sector))
            .GroupBy(i => i.Sector!, StringComparer.Ordinal)
            .Select(g => new CategoryCount(g.Key, g.Count()))
            .OrderBy(c => c.Name, StringComparer.Ordinal)
            .ToList();
        return new ExploreCategories(kinds, sectors);
    }

    public async Task<IReadOnlyList<ExploreItem>> GetTopMoversAsync(
        string direction,
        int limit,
        Guid userId,
        CancellationToken cancellationToken)
    {
        var ascending = string.Equals(direction, "losers", StringComparison.OrdinalIgnoreCase);
        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var prices = await queries.GetLatestPricesAsync(
            instruments.Select(i => i.Id).ToList(), cancellationToken);
        var byId = prices.ToDictionary(p => p.InstrumentId, StringComparer.Ordinal);
        var ranked = instruments
            .Select(i => new { Instrument = i, Price = byId.GetValueOrDefault(i.Id) })
            .Where(entry => entry.Price?.DailyChangePercent is not null)
            .OrderBy(entry => ascending
                ? entry.Price!.DailyChangePercent
                : -entry.Price!.DailyChangePercent)
            .ThenBy(entry => entry.Instrument.Symbol, StringComparer.Ordinal)
            .Take(Math.Clamp(limit, 1, MaxLimit))
            .ToList();
        var watched = await watchlist.GetWatchedInstrumentIdsAsync(userId, cancellationToken);
        return ranked
            .Select(entry => ToExploreItem(entry.Instrument, entry.Price, tokenized: null, watched))
            .ToList();
    }

    public async Task<IReadOnlyList<ExchangeStatusCalculator.ExchangeStatus>> GetExchangeStatusAsync(
        CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var instruments = await catalog.ListActiveInstrumentsAsync(cancellationToken);
        var names = options.Value.Exchanges.Keys
            .Concat(instruments
                .Select(i => i.ListingExchange)
                .Where(e => !string.IsNullOrWhiteSpace(e))
                .Select(e => e!))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();
        return names
            .Select(name => options.Value.Exchanges.TryGetValue(name, out var hours)
                ? ExchangeStatusCalculator.Evaluate(name, hours, now)
                : new ExchangeStatusCalculator.ExchangeStatus(name, "unknown", now, null))
            .ToList();
    }

    private async Task<Dictionary<string, MarketDataPrice>> PriceMapAsync(
        List<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        if (instrumentIds.Count == 0)
        {
            return new Dictionary<string, MarketDataPrice>(StringComparer.Ordinal);
        }

        var prices = await queries.GetLatestPricesAsync(instrumentIds, cancellationToken);
        return prices
            .GroupBy(p => p.InstrumentId, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.First(), StringComparer.Ordinal);
    }

    private static int? Rank(CatalogInstrument instrument, string term)
    {
        if (string.Equals(instrument.Symbol, term, StringComparison.OrdinalIgnoreCase))
        {
            return 0;
        }

        if (instrument.Symbol.StartsWith(term, StringComparison.OrdinalIgnoreCase))
        {
            return 1;
        }

        if (instrument.Name.Contains(term, StringComparison.OrdinalIgnoreCase))
        {
            return 2;
        }

        return null;
    }

    private static ExploreItem ToExploreItem(
        CatalogInstrument instrument,
        MarketDataPrice? price,
        IReadOnlySet<string>? tokenized,
        IReadOnlySet<string>? watched = null)
        => new(
            instrument.Id,
            instrument.Symbol,
            instrument.Name,
            instrument.Kind,
            instrument.ListingExchange,
            instrument.CountryOfListing,
            instrument.QuoteCurrency,
            instrument.Sector,
            instrument.LogoLink,
            tokenized?.Contains(instrument.Id),
            watched?.Contains(instrument.Id) ?? false,
            price);

    private static Result<T> Invalid<T>(string field, string message)
        => Result.Failure<T>(new Error(
            ErrorCodes.ValidationFailed,
            "The request is invalid.",
            ErrorType.Validation,
            [new ValidationFailure(field, message)]));

    private static bool TryDecodeCursor(string? cursor, out string symbol, out string id)
    {
        symbol = string.Empty;
        id = string.Empty;
        if (string.IsNullOrWhiteSpace(cursor))
        {
            return false;
        }

        if (string.IsNullOrWhiteSpace(cursor) || !CursorCodec.TryDecode(cursor, out var decoded) || decoded is null)
        {
            return false;
        }
        var separator = decoded.LastIndexOf('|');
        if (separator <= 0 || separator == decoded.Length - 1)
        {
            return false;
        }

        symbol = decoded[..separator];
        id = decoded[(separator + 1)..];
        return true;
    }

    internal sealed record SearchItem(
        string InstrumentId,
        string Symbol,
        string Name,
        string Kind,
        string? Exchange,
        string CountryOfListing,
        string QuoteCurrency,
        string? Sector,
        string? LogoLink,
        bool Tokenized,
        bool Watched,
        MarketDataPrice? Price);

    internal sealed record ExploreItem(
        string InstrumentId,
        string Symbol,
        string Name,
        string Kind,
        string? Exchange,
        string CountryOfListing,
        string QuoteCurrency,
        string? Sector,
        string? LogoLink,
        bool? Tokenized,
        bool Watched,
        MarketDataPrice? Price);

    internal sealed record ExplorePage(
        IReadOnlyList<ExploreItem> Items,
        string? NextCursor,
        bool HasMore);

    internal sealed record CategoryCount(string Name, int Count);

    internal sealed record ExploreCategories(
        IReadOnlyList<CategoryCount> Kinds,
        IReadOnlyList<CategoryCount> Sectors);
}
