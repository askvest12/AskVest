using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Configuration;
using AskVest.Modules.Portfolio.Contracts;
using AskVest.Modules.Portfolio.Domain;
using AskVest.Modules.Portfolio.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// Range-based portfolio performance from recorded snapshots. Ranges 1W and
/// longer read end-of-day points; 1D reads intraday slots. The final point is
/// always the live value, and the change excludes external cash flows.
/// </summary>
internal sealed class PortfolioPerformanceService(
    PortfolioService portfolioService,
    PortfolioDbContext db,
    IDisplayFx fx,
    IOptions<PortfolioOptions> options,
    TimeProvider timeProvider)
{
    public async Task<Result<PortfolioPerformance>> GetPerformanceAsync(
        Guid userId,
        Book book,
        string? range,
        string? currency,
        CancellationToken cancellationToken)
    {
        var rangeText = string.IsNullOrWhiteSpace(range) ? "1m" : range.Trim().ToLowerInvariant();
        var window = RangeWindow(rangeText, timeProvider.GetUtcNow());
        if (window is null)
        {
            return Result.Failure<PortfolioPerformance>(new Error(
                ErrorCodes.ValidationFailed,
                "The performance range is not recognized.",
                ErrorType.Validation));
        }

        var currencyText = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();
        if (currencyText.Length != 3 || !fx.TryGetRate("USD", currencyText, out var rate))
        {
            return Result.Failure<PortfolioPerformance>(new Error(
                ErrorCodes.ValidationFailed,
                "The display currency is not supported.",
                ErrorType.Validation));
        }

        var now = timeProvider.GetUtcNow();
        var bookText = book == Book.Practice ? "practice" : "real";
        var (kind, from) = window.Value;

        var snapshots = await db.PortfolioSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.UserId == userId
                && snapshot.Book == bookText
                && snapshot.Kind == kind
                && snapshot.Slot >= from)
            .OrderBy(snapshot => snapshot.Slot)
            .ToListAsync(cancellationToken);

        var movements = await portfolioService.LoadMovementsAsync(userId, book, cancellationToken);
        var empty = movements.Count == 0;

        var points = new List<PortfolioPerformancePoint>();
        foreach (var snapshot in snapshots)
        {
            // Eod values were captured near the configured hour, so the point
            // sits at that effective time rather than the slot date.
            var at = kind == PortfolioSnapshotService.EodKind
                ? snapshot.Slot.AddHours(options.Value.SnapshotEodHourUtc)
                : snapshot.Slot;
            points.Add(new PortfolioPerformancePoint(at, snapshot.TotalValue));
        }

        var flags = new List<string>();
        decimal? changePercent = null;
        PortfolioPerformanceChange? change = null;

        if (!empty)
        {
            var portfolio = await portfolioService.GetPortfolioAsync(userId, book, cancellationToken);
            if (portfolio.IsFailure)
            {
                return Result.Failure<PortfolioPerformance>(portfolio.Error!);
            }

            var liveValue = portfolio.Value.Totals.TotalValue;
            points.Add(new PortfolioPerformancePoint(now, liveValue));

            if (points.Count >= 2)
            {
                var first = points[0];
                var last = points[^1];
                var cashAssets = options.Value.CashEquivalentAssets
                    .Select(asset => asset.Trim().ToUpperInvariant())
                    .ToHashSet(StringComparer.Ordinal);
                if (PortfolioFlows.HasPracticeResetInWindow(movements, first.At, now))
                {
                    flags.Add("reset_in_range");
                }
                else
                {
                    var netFlow = PortfolioFlows.NetExternal(movements, cashAssets, first.At, now);
                    var amount = last.Value - first.Value - netFlow;
                    var basis = first.Value + netFlow;
                    var decimals = options.Value.DisplayDecimals;
                    changePercent = basis > 0m
                        ? PortfolioRounding.RoundDisplay(amount / basis * 100m, decimals)
                        : null;
                    change = new PortfolioPerformanceChange(
                        PortfolioRounding.RoundDisplay(amount * rate, decimals),
                        changePercent);
                }
            }
        }

        var firstActivity = movements.Count > 0 ? movements.Min(movement => movement.PostedAt) : (DateTimeOffset?)null;
        var earliest = snapshots.Count > 0 ? snapshots.Min(snapshot => snapshot.Slot) : (DateTimeOffset?)null;
        var historyAnchor = rangeText == "all" ? firstActivity ?? now : from;
        var granularity = kind == PortfolioSnapshotService.IntradayKind
            ? TimeSpan.FromMinutes(options.Value.SnapshotIntervalMinutes)
            : TimeSpan.FromDays(1);
        var partialHistory = !empty
            && (earliest is null || earliest.Value > historyAnchor.Add(granularity));
        if (earliest is null && !empty)
        {
            flags.Add("no_snapshot_history");
        }

        var decimalsFinal = options.Value.DisplayDecimals;
        var converted = points
            .Select(point => new PortfolioPerformancePoint(
                point.At,
                PortfolioRounding.RoundDisplay(point.Value * rate, decimalsFinal)))
            .ToList();

        return Result.Success(new PortfolioPerformance(
            bookText,
            rangeText,
            now,
            currencyText,
            converted,
            change,
            partialHistory,
            earliest,
            empty,
            flags));
    }

    private static (string Kind, DateTimeOffset From)? RangeWindow(string range, DateTimeOffset now)
    {
        var todayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        return range switch
        {
            "1d" => (PortfolioSnapshotService.IntradayKind, todayStart),
            "1w" => (PortfolioSnapshotService.EodKind, now.AddDays(-7)),
            "1m" => (PortfolioSnapshotService.EodKind, now.AddMonths(-1)),
            "3m" => (PortfolioSnapshotService.EodKind, now.AddMonths(-3)),
            "1y" => (PortfolioSnapshotService.EodKind, now.AddYears(-1)),
            "all" => (PortfolioSnapshotService.EodKind, DateTimeOffset.MinValue),
            _ => null,
        };
    }
}
