using AskVest.SharedKernel;

namespace AskVest.Modules.MarketData.Contracts;

public interface IMarketData
{
    Task<MarketDataPrice> GetLatestPriceAsync(string instrumentId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<MarketDataPrice>> GetLatestPricesAsync(
        IReadOnlyList<string> instrumentIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Cached or provider-filled candles for one instrument, interval and UTC
    /// range. Fails with marketdata.unavailable when nothing is cached and the
    /// provider fails; serves cached rows marked stale otherwise.
    /// </summary>
    Task<Result<MarketDataCandleSet>> GetCandlesAsync(
        string instrumentId,
        string interval,
        DateTimeOffset from,
        DateTimeOffset to,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Batched sparkline closes for many instruments at once. Each series is
    /// decimated to at most <paramref name="maxPoints"/> closing prices; an
    /// instrument with no usable candles maps to an empty series.
    /// </summary>
    Task<IReadOnlyDictionary<string, IReadOnlyList<decimal>>> GetSparklinesAsync(
        IReadOnlyList<string> instrumentIds,
        int maxPoints = 40,
        CancellationToken cancellationToken = default);
}
