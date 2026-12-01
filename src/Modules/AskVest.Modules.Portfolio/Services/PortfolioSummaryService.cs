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
/// The portfolio home-card summary. The headline balance includes uninvested
/// cash; today's change is contribution-adjusted so deposits, withdrawals and
/// grants never count as returns. All stored values are USD and convert to the
/// requested display currency at read time.
/// </summary>
internal sealed class PortfolioSummaryService(
    PortfolioService portfolioService,
    PortfolioDbContext db,
    IDisplayFx fx,
    IOptions<PortfolioOptions> options,
    TimeProvider timeProvider)
{
    public async Task<Result<PortfolioSummary>> GetSummaryAsync(
        Guid userId,
        Book book,
        string? currency,
        CancellationToken cancellationToken)
    {
        var currencyText = string.IsNullOrWhiteSpace(currency) ? "USD" : currency.Trim().ToUpperInvariant();
        if (currencyText.Length != 3 || !fx.TryGetRate("USD", currencyText, out var rate))
        {
            return Result.Failure<PortfolioSummary>(new Error(
                ErrorCodes.ValidationFailed,
                "The display currency is not supported.",
                ErrorType.Validation));
        }

        var portfolio = await portfolioService.GetPortfolioAsync(userId, book, cancellationToken);
        if (portfolio.IsFailure)
        {
            return Result.Failure<PortfolioSummary>(portfolio.Error!);
        }

        var response = portfolio.Value;
        var totals = response.Totals;
        var now = timeProvider.GetUtcNow();
        var todayStart = new DateTimeOffset(now.UtcDateTime.Date, TimeSpan.Zero);
        var bookText = book == Book.Practice ? "practice" : "real";
        var decimals = options.Value.DisplayDecimals;

        var movements = await portfolioService.LoadMovementsAsync(userId, book, cancellationToken);
        var empty = movements.Count == 0;

        var previousClose = await db.PortfolioSnapshots.AsNoTracking()
            .Where(snapshot => snapshot.UserId == userId
                && snapshot.Book == bookText
                && snapshot.Kind == PortfolioSnapshotService.EodKind
                && snapshot.Slot < todayStart)
            .OrderByDescending(snapshot => snapshot.Slot)
            .FirstOrDefaultAsync(cancellationToken);

        var flags = new List<string>();
        if (response.Partial)
        {
            flags.Add("partial_valuation");
        }

        decimal? changeAmount = null;
        decimal? changePercent = null;
        if (previousClose is null)
        {
            flags.Add("no_previous_close");
        }
        else
        {
            // The eod value was captured near the configured hour, so flows are
            // measured from that effective time rather than the slot date.
            var closeEffectiveAt = previousClose.Slot.AddHours(options.Value.SnapshotEodHourUtc);
            var cashAssets = CashAssets();
            if (PortfolioFlows.HasPracticeResetInWindow(movements, closeEffectiveAt, now))
            {
                flags.Add("reset_in_window");
            }
            else
            {
                var netFlow = PortfolioFlows.NetExternal(movements, cashAssets, closeEffectiveAt, now);
                var changeUsd = totals.TotalValue - previousClose.TotalValue - netFlow;
                var basis = previousClose.TotalValue + netFlow;
                changeAmount = PortfolioRounding.RoundDisplay(changeUsd, decimals);
                changePercent = basis > 0m
                    ? PortfolioRounding.RoundDisplay(changeUsd / basis * 100m, decimals)
                    : null;
            }
        }

        return Result.Success(new PortfolioSummary(
            bookText,
            now,
            currencyText,
            PortfolioRounding.RoundDisplay(totals.TotalValue * rate, decimals),
            IncludesCash: true,
            empty,
            response.Partial,
            changeAmount is { } delta ? new PortfolioSummaryChange(Conv(delta, rate, decimals), changePercent) : null,
            PortfolioRounding.RoundDisplay(totals.CostBasis * rate, decimals),
            PortfolioRounding.RoundDisplay(totals.HoldingsValue * rate, decimals),
            PortfolioRounding.RoundDisplay(totals.Cash * rate, decimals),
            PortfolioRounding.RoundDisplay(totals.Unrealized * rate, decimals),
            totals.CostBasis > 0m
                ? PortfolioRounding.RoundDisplay(totals.Unrealized / totals.CostBasis * 100m, decimals)
                : null,
            PortfolioRounding.RoundDisplay(totals.Realized * rate, decimals),
            flags));
    }

    private HashSet<string> CashAssets()
        => options.Value.CashEquivalentAssets
            .Select(asset => asset.Trim().ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);

    private static decimal Conv(decimal value, decimal rate, int decimals)
        => PortfolioRounding.RoundDisplay(value * rate, decimals);
}
