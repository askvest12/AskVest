using AskVest.Modules.MarketData.Contracts;
using AskVest.SharedKernel;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// Registered when MarketData:Enabled is false so dependent modules still
/// resolve IMarketData. Every answer fails closed: prices report unusable
/// for execution and candle reads return marketdata.unavailable.
/// </summary>
internal sealed class DisabledMarketData : IMarketData
{
    public Task<MarketDataPrice> GetLatestPriceAsync(
        string instrumentId,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Unavailable(instrumentId));

    public Task<IReadOnlyList<MarketDataPrice>> GetLatestPricesAsync(
        IReadOnlyList<string> instrumentIds,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyList<MarketDataPrice>>(
            instrumentIds.Select(Unavailable).ToList());

    public Task<Result<MarketDataCandleSet>> GetCandlesAsync(
        string instrumentId,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default)
        => Task.FromResult(Result.Failure<MarketDataCandleSet>(new Error(
            ErrorCodes.MarketDataUnavailable,
            "Market data is disabled.",
            ErrorType.Unavailable)));

    public Task<IReadOnlyDictionary<string, IReadOnlyList<decimal>>> GetSparklinesAsync(
        IReadOnlyList<string> instrumentIds,
        int maxPoints = 40,
        CancellationToken cancellationToken = default)
        => Task.FromResult<IReadOnlyDictionary<string, IReadOnlyList<decimal>>>(
            instrumentIds.Distinct(StringComparer.Ordinal)
                .ToDictionary(id => id, _ => (IReadOnlyList<decimal>)[], StringComparer.Ordinal));

    private static MarketDataPrice Unavailable(string instrumentId)
        => new(
            instrumentId,
            null,
            null,
            null,
            0,
            "unavailable",
            "unavailable",
            false,
            "disabled",
            null);
}
