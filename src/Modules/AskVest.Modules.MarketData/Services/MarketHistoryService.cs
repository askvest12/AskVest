using AskVest.Modules.MarketData.Contracts;
using AskVest.SharedKernel;
using Microsoft.Extensions.Options;
using AskVest.Modules.MarketData.Configuration;

namespace AskVest.Modules.MarketData.Services;

/// <summary>
/// Named-range price history for charts and sparklines. Maps each range to a
/// candle interval, then decimates to the point budget for the variant.
/// </summary>
internal sealed class MarketHistoryService(
    MarketDataQueryService queries,
    IOptions<MarketDataOptions> options,
    TimeProvider timeProvider)
{
    public const int ChartMaxPoints = 200;
    public const int SparklineMaxPoints = 40;

    private static readonly Dictionary<string, RangePlan> Plans =
        new Dictionary<string, RangePlan>(StringComparer.OrdinalIgnoreCase)
        {
            ["1d"] = new("15m", 1, ChartMaxPoints, SparklineMaxPoints),
            ["1w"] = new("1h", 7, ChartMaxPoints, SparklineMaxPoints),
            ["1m"] = new("1d", 31, ChartMaxPoints, SparklineMaxPoints),
            ["3m"] = new("1d", 92, ChartMaxPoints, SparklineMaxPoints),
            ["1y"] = new("1wk", 366, ChartMaxPoints, SparklineMaxPoints),
            ["all"] = new("1wk", int.MaxValue, ChartMaxPoints, SparklineMaxPoints),
        };

    public async Task<Result<HistoryResponse>> GetHistoryAsync(
        string instrumentId,
        string range,
        bool sparkline,
        CancellationToken cancellationToken)
    {
        if (!Plans.TryGetValue(range.Trim(), out var plan))
        {
            return Result.Failure<HistoryResponse>(new Error(
                ErrorCodes.ValidationFailed,
                "The range must be one of 1d, 1w, 1m, 3m, 1y or all.",
                ErrorType.Validation,
                [new ValidationFailure("range", "Unsupported range.")]));
        }

        var now = timeProvider.GetUtcNow();
        var maxDays = plan.Interval == "1wk"
            ? options.Value.CandleIntervals
                .FirstOrDefault(o => o.Interval == "1wk")?.MaxRangeDays ?? 3500
            : plan.Days;
        var days = plan.Days == int.MaxValue ? Math.Max(1, maxDays - 7) : Math.Min(plan.Days, maxDays);
        var from = now.AddDays(-days);

        var result = await queries.GetCandlesAsync(
            instrumentId, plan.Interval, from, now, cancellationToken);
        if (result.IsFailure)
        {
            return Result.Failure<HistoryResponse>(result.Error!);
        }

        var budget = sparkline ? plan.SparklinePoints : plan.ChartPoints;
        var points = Decimate(result.Value.Candles, budget);
        return Result.Success(new HistoryResponse(
            range.Trim().ToLowerInvariant(),
            plan.Interval,
            result.Value.Stale,
            sparkline,
            points));
    }

    internal static IReadOnlyList<MarketDataCandle> Decimate(
        IReadOnlyList<MarketDataCandle> candles,
        int maxPoints)
    {
        if (candles.Count <= maxPoints)
        {
            return candles;
        }

        var step = (candles.Count - 1) / (double)(maxPoints - 1);
        var picked = new List<MarketDataCandle>(maxPoints);
        for (var index = 0; index < maxPoints; index++)
        {
            picked.Add(candles[(int)Math.Round(index * step)]);
        }

        if (!ReferenceEquals(picked[^1], candles[^1]))
        {
            picked[^1] = candles[^1];
        }

        return picked;
    }

    private sealed record RangePlan(
        string Interval,
        int Days,
        int ChartPoints,
        int SparklinePoints);

    internal sealed record HistoryResponse(
        string Range,
        string Interval,
        bool Stale,
        bool Sparkline,
        IReadOnlyList<MarketDataCandle> Points);
}
