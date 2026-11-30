using System.Text.Json;
using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.MarketData.Configuration;
using AskVest.Modules.MarketData.Domain;
using AskVest.Modules.MarketData.Providers;
using AskVest.Modules.MarketData.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Json;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.MarketData.Endpoints;

public static class MarketDataEndpoints
{
    private const int MaxPriceBatch = 50;

    public static void Map(RouteGroupBuilder api, bool probesEnabled)
    {
        api.MapGet("/marketdata/prices", PricesAsync)
            .WithName("GetMarketDataPrices")
            .WithSummary("Latest prices for up to 50 catalog instruments, in request order.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/instruments/{instrumentId}/candles", CandlesAsync)
            .WithName("GetMarketDataCandles")
            .WithSummary("Cached or provider candles for one instrument.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/instruments/{instrumentId}/history", HistoryAsync)
            .WithName("GetMarketDataHistory")
            .WithSummary("Named-range price history for charts, with a sparkline variant.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/search", SearchAsync)
            .WithName("SearchMarketData")
            .WithSummary("Ranked instrument search: exact symbol, then prefix, then name.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/popular", PopularAsync)
            .WithName("GetMarketDataPopular")
            .WithSummary("Curated popular instruments with latest prices.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/explore/categories", CategoriesAsync)
            .WithName("GetMarketDataExploreCategories")
            .WithSummary("Instrument kinds and sectors with counts.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/explore/top-movers", TopMoversAsync)
            .WithName("GetMarketDataTopMovers")
            .WithSummary("Instruments with the largest daily percent moves.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/explore", ExploreAsync)
            .WithName("ExploreMarketData")
            .WithSummary("Paginated instrument browse with kind, sector and tokenized filters.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/status", StatusAsync)
            .WithName("GetMarketDataStatus")
            .WithSummary("Open, closed and next-open per exchange.")
            .WithTags("MarketData");

        api.MapGet("/marketdata/stream", StreamAsync)
            .WithName("StreamMarketData")
            .WithSummary("Server-sent price updates for subscribed instruments.")
            .WithTags("MarketData");

        if (!probesEnabled)
        {
            return;
        }

        api.MapPost("/diagnostics/marketdata-scenario", ScenarioProbeAsync)
            .WithName("SetMarketDataScenario")
            .WithSummary("Diagnostic: set the fake market data provider scenario and run one poll cycle.")
            .WithTags("Diagnostics")
            .WithMetadata(new RequiresIdempotencyAttribute())
            .ExcludeFromDescription();
    }

    private static async Task<IResult> PricesAsync(
        HttpContext httpContext,
        string? instrumentIds,
        MarketDataQueryService queryService,
        CancellationToken cancellationToken)
    {
        var ids = (instrumentIds ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .ToList();
        if (ids.Count == 0 || ids.Count > MaxPriceBatch)
        {
            return MarketDataResults.Error(
                new Error(
                    ErrorCodes.ValidationFailed,
                    "instrumentIds must contain between 1 and 50 ids.",
                    ErrorType.Validation),
                httpContext);
        }

        var prices = await queryService.GetLatestPricesAsync(ids, cancellationToken);
        return MarketDataResults.Ok(prices, "Prices retrieved.", httpContext);
    }

    private static async Task<IResult> CandlesAsync(
        HttpContext httpContext,
        string instrumentId,
        string? interval,
        string? from,
        string? to,
        CandleService candleService,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(interval)
            || !DateTimeOffset.TryParse(from, out var fromValue)
            || !DateTimeOffset.TryParse(to, out var toValue))
        {
            return MarketDataResults.Error(
                new Error(
                    ErrorCodes.ValidationFailed,
                    "interval, from and to are required and must be valid.",
                    ErrorType.Validation),
                httpContext);
        }

        var result = await candleService.GetCandlesAsync(
            instrumentId,
            interval.Trim(),
            fromValue.ToUniversalTime(),
            toValue.ToUniversalTime(),
            cancellationToken);
        return result.IsSuccess
            ? MarketDataResults.Ok(result.Value, "Candles retrieved.", httpContext)
            : MarketDataResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> HistoryAsync(
        HttpContext httpContext,
        string instrumentId,
        string? range,
        bool? sparkline,
        MarketHistoryService history,
        CancellationToken cancellationToken)
    {
        var result = await history.GetHistoryAsync(
            instrumentId,
            range ?? string.Empty,
            sparkline == true,
            cancellationToken);
        return result.IsSuccess
            ? MarketDataResults.Ok(result.Value, "History retrieved.", httpContext)
            : MarketDataResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> SearchAsync(
        HttpContext httpContext,
        string? q,
        int? limit,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var result = await explore.SearchAsync(
            q ?? string.Empty,
            limit ?? MarketExploreService.DefaultLimit,
            CurrentUserId(httpContext),
            cancellationToken);
        return result.IsSuccess
            ? MarketDataResults.Ok(result.Value, "Search completed.", httpContext)
            : MarketDataResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> PopularAsync(
        HttpContext httpContext,
        int? limit,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var items = await explore.GetPopularAsync(
            limit ?? MarketExploreService.DefaultLimit,
            CurrentUserId(httpContext),
            cancellationToken);
        return MarketDataResults.Ok(items, "Popular instruments loaded.", httpContext);
    }

    private static async Task<IResult> CategoriesAsync(
        HttpContext httpContext,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var categories = await explore.GetCategoriesAsync(cancellationToken);
        return MarketDataResults.Ok(categories, "Categories loaded.", httpContext);
    }

    private static async Task<IResult> TopMoversAsync(
        HttpContext httpContext,
        string? direction,
        int? limit,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var dir = direction?.Trim().ToLowerInvariant() ?? "gainers";
        if (dir is not ("gainers" or "losers"))
        {
            return MarketDataResults.Error(
                new Error(
                    ErrorCodes.ValidationFailed,
                    "direction must be 'gainers' or 'losers'.",
                    ErrorType.Validation),
                httpContext);
        }

        var items = await explore.GetTopMoversAsync(
            dir,
            limit ?? MarketExploreService.DefaultLimit,
            CurrentUserId(httpContext),
            cancellationToken);
        return MarketDataResults.Ok(items, "Top movers loaded.", httpContext);
    }

    private static async Task<IResult> ExploreAsync(
        HttpContext httpContext,
        string? kind,
        string? sector,
        string? tokenized,
        string? cursor,
        int? limit,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var result = await explore.ExploreAsync(
            kind,
            sector,
            tokenized,
            cursor,
            limit ?? MarketExploreService.DefaultLimit,
            CurrentUserId(httpContext),
            cancellationToken);
        return result.IsSuccess
            ? MarketDataResults.Ok(result.Value, "Instruments loaded.", httpContext)
            : MarketDataResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> StatusAsync(
        HttpContext httpContext,
        MarketExploreService explore,
        CancellationToken cancellationToken)
    {
        var status = await explore.GetExchangeStatusAsync(cancellationToken);
        return MarketDataResults.Ok(status, "Exchange status loaded.", httpContext);
    }

    private static async Task StreamAsync(
        HttpContext httpContext,
        string? symbols,
        PriceStreamHub hub,
        MarketDataQueryService queries,
        ICatalog catalog,
        IOptions<MarketDataOptions> options,
        IOptions<JsonOptions> jsonOptions,
        TimeProvider timeProvider,
        CancellationToken cancellationToken)
    {
        var settings = options.Value;
        var ids = (symbols ?? string.Empty)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var invalid = ids.Count == 0
            || ids.Count > settings.MaxStreamSymbols
            || ids.Any(string.IsNullOrWhiteSpace);
        if (!invalid)
        {
            var active = (await catalog.ListActiveInstrumentsAsync(cancellationToken))
                .Select(i => i.Id)
                .ToHashSet(StringComparer.Ordinal);
            invalid = ids.Any(id => !active.Contains(id));
        }

        if (invalid)
        {
            await MarketDataResults.Error(
                new Error(
                    ErrorCodes.ValidationFailed,
                    $"symbols must contain between 1 and {settings.MaxStreamSymbols} active instrument ids.",
                    ErrorType.Validation),
                httpContext).ExecuteAsync(httpContext);
            return;
        }

        var serializerOptions = jsonOptions.Value.SerializerOptions;
        var subscribed = ids.ToHashSet(StringComparer.Ordinal);
        httpContext.Response.ContentType = "text/event-stream";
        httpContext.Response.Headers.CacheControl = "no-cache";
        httpContext.Response.Headers["X-Accel-Buffering"] = "no";

        await WritePricesAsync(httpContext, queries, serializerOptions, ids, cancellationToken);

        using var subscription = hub.Subscribe(subscribed, capacity: 4);
        var heartbeat = TimeSpan.FromSeconds(settings.StreamHeartbeatSeconds);
        try
        {
            var pending = subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
            while (!cancellationToken.IsCancellationRequested)
            {
                var delay = Task.Delay(heartbeat, timeProvider, cancellationToken);
                var finished = await Task.WhenAny(pending, delay);
                if (finished == delay)
                {
                    await httpContext.Response.WriteAsync(": heartbeat\n\n", cancellationToken);
                    await httpContext.Response.Body.FlushAsync(cancellationToken);
                    continue;
                }

                if (await pending)
                {
                    while (subscription.Reader.TryRead(out var tick))
                    {
                        var changed = tick.InstrumentIds.Where(subscribed.Contains).ToList();
                        if (changed.Count > 0)
                        {
                            await WritePricesAsync(httpContext, queries, serializerOptions, changed, cancellationToken);
                        }
                    }
                }

                pending = subscription.Reader.WaitToReadAsync(cancellationToken).AsTask();
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    private static async Task WritePricesAsync(
        HttpContext httpContext,
        MarketDataQueryService queries,
        JsonSerializerOptions serializerOptions,
        IReadOnlyList<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        var prices = await queries.GetLatestPricesAsync(instrumentIds, cancellationToken);
        var payload = JsonSerializer.Serialize(new { prices }, serializerOptions);
        await httpContext.Response.WriteAsync($"event: prices\ndata: {payload}\n\n", cancellationToken);
        await httpContext.Response.Body.FlushAsync(cancellationToken);
    }

    private static async Task<IResult> ScenarioProbeAsync(
        HttpContext httpContext,
        ScenarioProbeRequest request,
        IMarketDataProvider provider,
        PricePoller poller,
        CancellationToken cancellationToken)
    {
        if (provider is not FakeMarketDataProvider fake)
        {
            return MarketDataResults.Ok(
                new { applied = false },
                "Probe ignored: the configured provider is not the fake.",
                httpContext);
        }

        var scenario = request.Scenario?.Trim() ?? string.Empty;
        if (!MarketDataVocabulary.Scenarios.Contains(scenario))
        {
            return MarketDataResults.Error(
                new Error(ErrorCodes.ValidationFailed, "The scenario is not recognized.", ErrorType.Validation),
                httpContext);
        }

        fake.SetScenario(scenario);
        var polled = await poller.RunCycleAsync(cancellationToken);
        return MarketDataResults.Ok(
            new { applied = true, polled },
            "Scenario set and one poll cycle ran.",
            httpContext);
    }

    private sealed record ScenarioProbeRequest(string? Scenario);

    private static Guid CurrentUserId(HttpContext httpContext)
        => Guid.Parse(httpContext.User.FindFirst("sub")!.Value);
}
