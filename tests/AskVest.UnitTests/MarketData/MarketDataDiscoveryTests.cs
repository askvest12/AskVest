using AskVest.Modules.MarketData.Contracts;
using AskVest.Modules.MarketData.Services;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.MarketData;

public sealed class MarketDataDiscoveryTests
{
    private static MarketDataPrice Price(decimal? price, decimal? previousClose)
        => new("instr-1", price, "USD", DateTimeOffset.UnixEpoch, 0, "regular", "live", true, "src", previousClose);

    [Fact]
    public void Daily_change_is_price_minus_previous_close()
    {
        Price(110m, 100m).DailyChange.ShouldBe(10m);
        Price(90m, 100m).DailyChange.ShouldBe(-10m);
    }

    [Fact]
    public void Daily_change_is_null_without_both_sides()
    {
        Price(null, 100m).DailyChange.ShouldBeNull();
        Price(100m, null).DailyChange.ShouldBeNull();
        Price(100m, 0m).DailyChangePercent.ShouldBeNull();
    }

    [Fact]
    public void Daily_change_percent_uses_previous_close()
    {
        Price(110m, 100m).DailyChangePercent.ShouldBe(10m);
        Price(95m, 100m).DailyChangePercent.ShouldBe(-5m);
    }

    [Fact]
    public void Decimate_keeps_endpoints_and_orders_points()
    {
        var candles = Enumerable.Range(0, 100)
            .Select(i => new MarketDataCandle(
                DateTimeOffset.UnixEpoch.AddMinutes(i), i, i, i, i, 0, true, false))
            .ToList();
        var result = MarketHistoryService.Decimate(candles, 40);
        result.Count.ShouldBe(40);
        result[0].OpenTime.ShouldBe(candles[0].OpenTime);
        result[^1].OpenTime.ShouldBe(candles[^1].OpenTime);
        result.Select(c => c.OpenTime).ShouldBeInOrder();
    }

    [Fact]
    public void Decimate_returns_input_when_within_budget()
    {
        var candles = new List<MarketDataCandle>
        {
            new(DateTimeOffset.UnixEpoch, 1, 1, 1, 1, 0, true, false),
        };
        MarketHistoryService.Decimate(candles, 40).ShouldBeSameAs(candles);
    }
}
