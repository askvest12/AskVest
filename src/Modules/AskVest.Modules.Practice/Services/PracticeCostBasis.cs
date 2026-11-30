using AskVest.Modules.Practice.Domain;
using AskVest.Modules.Practice.Persistence.Entities;

namespace AskVest.Modules.Practice.Services;

/// <summary>
/// Replays filled practice orders into per-instrument positions under the
/// weighted average cost method. Buy cost includes the fee because the order's
/// cash amount is the total cash spent; sell proceeds are net of fee. Orders
/// must arrive filtered to the current reset epoch and ordered by creation.
/// </summary>
internal static class PracticeCostBasis
{
    public static PracticeCostState Replay(IEnumerable<PracticeOrder> orders)
    {
        var state = new PracticeCostState();
        foreach (var order in orders)
        {
            if (order.State != PracticeOrderState.Filled
                || order.FilledQuantity is not { } quantity
                || quantity <= 0m)
            {
                continue;
            }

            if (order.Side == PracticeOrderSide.Buy)
            {
                state.Quantity += quantity;
                state.TotalCost += order.CashAmount ?? 0m;
                continue;
            }

            var proceeds = order.CashAmount ?? 0m;
            if (quantity > state.Quantity)
            {
                // Oversell against replay state: realize against everything left.
                state.RealizedGain += proceeds - state.TotalCost;
                state.RealizedGain = PracticeRounding.RoundMoney(state.RealizedGain);
                state.Quantity = 0m;
                state.TotalCost = 0m;
                state.HasInconsistency = true;
                continue;
            }

            var averageCost = state.Quantity > 0m ? state.TotalCost / state.Quantity : 0m;
            var removedCost = PracticeRounding.RoundMoney(averageCost * quantity);
            state.Quantity -= quantity;
            state.TotalCost -= removedCost;
            state.RealizedGain += proceeds - removedCost;
            state.RealizedGain = PracticeRounding.RoundMoney(state.RealizedGain);
            if (state.Quantity <= 0m)
            {
                // Rounding dust on a closed position belongs to realized gain.
                state.RealizedGain += state.TotalCost;
                state.RealizedGain = PracticeRounding.RoundMoney(state.RealizedGain);
                state.TotalCost = 0m;
                state.Quantity = 0m;
            }
        }

        return state;
    }

    /// <summary>
    /// Realized gain for one sell given the state replayed from earlier orders.
    /// </summary>
    public static decimal RealizedGainFor(PracticeCostState state, decimal quantity, decimal proceeds)
    {
        if (quantity >= state.Quantity)
        {
            return PracticeRounding.RoundMoney(proceeds - state.TotalCost);
        }

        var averageCost = state.TotalCost / state.Quantity;
        return PracticeRounding.RoundMoney(proceeds - PracticeRounding.RoundMoney(averageCost * quantity));
    }

    internal sealed class PracticeCostState
    {
        public decimal Quantity { get; set; }

        public decimal TotalCost { get; set; }

        public decimal RealizedGain { get; set; }

        public bool HasInconsistency { get; set; }
    }
}
