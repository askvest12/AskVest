using AskVest.Modules.MarketData.Contracts;
using AskVest.Modules.Practice.Persistence.Entities;
using AskVest.SharedKernel;

namespace AskVest.Modules.Practice.Services;

/// <summary>
/// The single execution boundary for practice orders. The practice
/// implementation fills immediately at the current usable quote with no
/// market-hours wait; Phase 12's real-money path implements the same shape
/// behind quote-bound, grant-authorized execution.
/// </summary>
internal interface IPracticeExecutor
{
    Task<Result<PracticeFillOutcome>> FillMarketBuyAsync(
        Guid userId,
        string instrumentId,
        string assetCode,
        decimal amount,
        MarketDataPrice price,
        Guid orderId,
        CancellationToken cancellationToken);

    Task<Result<PracticeFillOutcome>> FillMarketSellAsync(
        Guid userId,
        string instrumentId,
        string assetCode,
        decimal? quantity,
        bool sellAll,
        MarketDataPrice price,
        Guid orderId,
        CancellationToken cancellationToken);

    /// <summary>
    /// Fills an open stop-loss order whose held quantity is sold at the
    /// current price.
    /// </summary>
    Task<Result<PracticeFillOutcome>> FillHeldSellAsync(
        PracticeOrder order,
        string assetCode,
        MarketDataPrice price,
        CancellationToken cancellationToken);
}

internal sealed record PracticeFillOutcome(
    Guid JournalId,
    decimal Quantity,
    decimal CashAmount,
    decimal Fee,
    decimal? RealizedGain);
