using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.MarketData.Contracts;
using AskVest.Modules.Practice.Configuration;
using AskVest.Modules.Practice.Domain;
using AskVest.Modules.Practice.Endpoints;
using AskVest.Modules.Practice.Persistence;
using AskVest.Modules.Practice.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Practice.Services;

/// <summary>
/// Practice execution: fills immediately at the supplied usable quote. All
/// balance checks, order math, journal posting and realized-gain accounting
/// happen inside the caller's transaction scope.
/// </summary>
internal sealed class PracticeQuoteExecutor(
    PracticeDbContext db,
    ILedger ledger,
    IOptions<PracticeOptions> options) : IPracticeExecutor
{
    public async Task<Result<PracticeFillOutcome>> FillMarketBuyAsync(
        Guid userId,
        string instrumentId,
        string assetCode,
        decimal amount,
        MarketDataPrice price,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        if (amount < options.Value.MinOrderAmount)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid("amount_below_minimum"));
        }

        if (amount > options.Value.MaxOrderAmount)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid("amount_above_maximum"));
        }

        var computation = PracticeOrderMath.ComputeBuy(
            amount, price.Price!.Value, options.Value.CreditsPerUsd,
            options.Value.QuantityScale, options.Value.FeeBasisPoints);
        if (computation.Quantity == 0m || computation.Cost == 0m)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid("quantity_rounds_to_zero"));
        }

        var journal = PracticeOrderFills.BuyFill(
            orderId, userId, assetCode, computation.Quantity, computation.Cost, computation.Fee);
        var posted = await ledger.PostJournalAsync(journal, cancellationToken);
        if (posted.IsFailure)
        {
            return Result.Failure<PracticeFillOutcome>(posted.Error!);
        }

        return Result.Success(new PracticeFillOutcome(
            posted.Value.Id,
            computation.Quantity,
            computation.Cost + computation.Fee,
            computation.Fee,
            null));
    }

    public async Task<Result<PracticeFillOutcome>> FillMarketSellAsync(
        Guid userId,
        string instrumentId,
        string assetCode,
        decimal? quantity,
        bool sellAll,
        MarketDataPrice price,
        Guid orderId,
        CancellationToken cancellationToken)
    {
        var resolved = await ResolveSellQuantityAsync(userId, assetCode, quantity, sellAll, cancellationToken);
        if (resolved.IsFailure)
        {
            return Result.Failure<PracticeFillOutcome>(resolved.Error!);
        }

        var computation = PracticeOrderMath.ComputeSell(
            resolved.Value, price.Price!.Value, options.Value.CreditsPerUsd,
            options.Value.FeeBasisPoints);
        if (computation.Proceeds < options.Value.MinOrderAmount
            || computation.Proceeds > options.Value.MaxOrderAmount)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid(
                computation.Proceeds < options.Value.MinOrderAmount
                    ? "proceeds_below_minimum"
                    : "proceeds_above_maximum"));
        }

        if (computation.Proceeds == 0m)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid("proceeds_round_to_zero"));
        }

        var realized = await RealizedGainAsync(userId, instrumentId, resolved.Value, computation.Proceeds - computation.Fee, cancellationToken);
        var journal = PracticeOrderFills.SellFill(
            orderId, userId, assetCode, resolved.Value, computation.Proceeds, computation.Fee, fromHeld: false);
        var posted = await ledger.PostJournalAsync(journal, cancellationToken);
        if (posted.IsFailure)
        {
            return Result.Failure<PracticeFillOutcome>(posted.Error!);
        }

        return Result.Success(new PracticeFillOutcome(
            posted.Value.Id,
            resolved.Value,
            computation.Proceeds - computation.Fee,
            computation.Fee,
            realized));
    }

    public async Task<Result<PracticeFillOutcome>> FillHeldSellAsync(
        PracticeOrder order,
        string assetCode,
        MarketDataPrice price,
        CancellationToken cancellationToken)
    {
        if (order.RequestedQuantity is not { } quantity || quantity <= 0m)
        {
            return Result.Failure<PracticeFillOutcome>(PracticeOrderService.OrderInvalid("held sell has no quantity"));
        }

        var computation = PracticeOrderMath.ComputeSell(
            quantity, price.Price!.Value, options.Value.CreditsPerUsd,
            options.Value.FeeBasisPoints);
        var realized = await RealizedGainAsync(
            order.UserId, order.InstrumentId, quantity, computation.Proceeds - computation.Fee, cancellationToken);
        var journal = PracticeOrderFills.SellFill(
            order.Id, order.UserId, assetCode, quantity,
            computation.Proceeds, computation.Fee, fromHeld: true);
        var posted = await ledger.PostJournalAsync(journal, cancellationToken);
        if (posted.IsFailure)
        {
            return Result.Failure<PracticeFillOutcome>(posted.Error!);
        }

        return Result.Success(new PracticeFillOutcome(
            posted.Value.Id,
            quantity,
            computation.Proceeds - computation.Fee,
            computation.Fee,
            realized));
    }

    private async Task<Result<decimal>> ResolveSellQuantityAsync(
        Guid userId,
        string assetCode,
        decimal? quantity,
        bool sellAll,
        CancellationToken cancellationToken)
    {
        var balances = await ledger.GetBalancesAsync(userId, Book.Practice, cancellationToken);
        if (balances.IsFailure)
        {
            return Result.Failure<decimal>(balances.Error!);
        }

        var available = balances.Value
            .FirstOrDefault(balance => balance.AssetCode == assetCode)?.Available ?? 0m;
        var resolved = sellAll
            ? available
            : PracticeRounding.RoundQuantity(quantity!.Value, options.Value.QuantityScale);
        if (available <= 0m || resolved <= 0m || resolved > available)
        {
            return Result.Failure<decimal>(new Error(
                ErrorCodes.PracticeInsufficientPosition,
                "The sell quantity exceeds the available practice position.",
                ErrorType.BusinessRule));
        }

        return Result.Success(resolved);
    }

    /// <summary>
    /// Replays the caller's filled orders since the latest reset to price this
    /// sale's realized gain under average cost.
    /// </summary>
    private async Task<decimal> RealizedGainAsync(
        Guid userId,
        string instrumentId,
        decimal quantity,
        decimal proceeds,
        CancellationToken cancellationToken)
    {
        var lastReset = await db.PracticeEvents.AsNoTracking()
            .Where(practiceEvent => practiceEvent.UserId == userId
                && practiceEvent.EventType == PracticeEventType.AccountReset)
            .MaxAsync(practiceEvent => (DateTimeOffset?)practiceEvent.OccurredAt, cancellationToken);
        var orders = await db.PracticeOrders.AsNoTracking()
            .Where(order => order.UserId == userId
                && order.InstrumentId == instrumentId
                && order.State == PracticeOrderState.Filled
                && (lastReset == null || order.CreatedAt > lastReset))
            .OrderBy(order => order.CreatedAt)
            .ThenBy(order => order.Id)
            .ToListAsync(cancellationToken);
        var state = PracticeCostBasis.Replay(orders);
        return PracticeCostBasis.RealizedGainFor(state, quantity, proceeds);
    }
}
