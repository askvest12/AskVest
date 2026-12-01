using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Configuration;
using AskVest.Modules.Portfolio.Contracts;
using AskVest.Modules.Portfolio.Persistence;
using AskVest.Modules.Portfolio.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// Records portfolio valuation snapshots. Intraday slots are upserted so the
/// latest value in each interval bucket wins; the end-of-day slot is written
/// once per UTC day at the first capture after the configured hour.
/// </summary>
internal sealed class PortfolioSnapshotService(
    IPortfolio portfolio,
    PortfolioDbContext db,
    IOptions<PortfolioOptions> options)
{
    internal const string IntradayKind = "intraday";

    internal const string EodKind = "eod";

    public async Task CaptureAsync(Guid userId, Book book, DateTimeOffset at, CancellationToken cancellationToken)
    {
        var response = await portfolio.GetPortfolioAsync(userId, book, cancellationToken);
        if (response.IsFailure)
        {
            return;
        }

        var totals = response.Value.Totals;
        var bookText = book == Book.Practice ? "practice" : "real";
        var interval = TimeSpan.FromMinutes(options.Value.SnapshotIntervalMinutes);
        var ticksPerSlot = interval.Ticks;
        var intradaySlot = new DateTimeOffset((at.UtcTicks / ticksPerSlot) * ticksPerSlot, TimeSpan.Zero);
        await UpsertAsync(userId, bookText, IntradayKind, intradaySlot, totals, at, cancellationToken);

        if (at.TimeOfDay < TimeSpan.FromHours(options.Value.SnapshotEodHourUtc))
        {
            return;
        }

        var eodSlot = new DateTimeOffset(at.UtcDateTime.Date, TimeSpan.Zero);
        var exists = await db.PortfolioSnapshots.AnyAsync(
            snapshot => snapshot.UserId == userId
                && snapshot.Book == bookText
                && snapshot.Kind == EodKind
                && snapshot.Slot == eodSlot,
            cancellationToken);
        if (exists)
        {
            return;
        }

        db.PortfolioSnapshots.Add(new PortfolioSnapshot
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Book = bookText,
            Kind = EodKind,
            Slot = eodSlot,
            TotalValue = totals.TotalValue,
            CashValue = totals.Cash,
            HoldingsValue = totals.HoldingsValue,
            CreatedAt = at,
        });
        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task UpsertAsync(
        Guid userId,
        string bookText,
        string kind,
        DateTimeOffset slot,
        PortfolioTotals totals,
        DateTimeOffset at,
        CancellationToken cancellationToken)
    {
        var existing = await db.PortfolioSnapshots.FirstOrDefaultAsync(
            snapshot => snapshot.UserId == userId
                && snapshot.Book == bookText
                && snapshot.Kind == kind
                && snapshot.Slot == slot,
            cancellationToken);
        if (existing is null)
        {
            db.PortfolioSnapshots.Add(new PortfolioSnapshot
            {
                Id = Guid.CreateVersion7(),
                UserId = userId,
                Book = bookText,
                Kind = kind,
                Slot = slot,
                TotalValue = totals.TotalValue,
                CashValue = totals.Cash,
                HoldingsValue = totals.HoldingsValue,
                CreatedAt = at,
            });
        }
        else
        {
            existing.TotalValue = totals.TotalValue;
            existing.CashValue = totals.Cash;
            existing.HoldingsValue = totals.HoldingsValue;
        }

        await db.SaveChangesAsync(cancellationToken);
    }
}
