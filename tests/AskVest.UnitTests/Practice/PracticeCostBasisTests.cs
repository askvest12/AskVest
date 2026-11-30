using AskVest.Modules.Practice.Domain;
using AskVest.Modules.Practice.Persistence.Entities;
using AskVest.Modules.Practice.Services;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Practice;

public sealed class PracticeCostBasisTests
{
    private static PracticeOrder Order(
        PracticeOrderSide side,
        decimal quantity,
        decimal cashAmount,
        int index)
        => new()
        {
            Id = Guid.CreateVersion7(),
            UserId = Guid.CreateVersion7(),
            InstrumentId = "instr-1",
            Side = side,
            Type = PracticeOrderType.Market,
            State = PracticeOrderState.Filled,
            FilledQuantity = quantity,
            CashAmount = cashAmount,
            CreatedAt = new DateTimeOffset(2026, 1, 1, 0, 0, index, TimeSpan.Zero),
        };

    [Fact]
    public void Buy_Then_Partial_Sell_Realizes_Against_Average_Cost()
    {
        var orders = new[]
        {
            Order(PracticeOrderSide.Buy, 10m, 105m, 0),   // 10 units, 105 spent incl fee
            Order(PracticeOrderSide.Sell, 4m, 50m, 1),   // sell 4 for 50 net
        };

        var state = PracticeCostBasis.Replay(orders);

        state.Quantity.ShouldBe(6m);
        state.TotalCost.ShouldBe(63m);
        state.RealizedGain.ShouldBe(8m); // 50 - 10.5 * 4
        state.HasInconsistency.ShouldBeFalse();
    }

    [Fact]
    public void Full_Sell_Realizes_Everything_Remaining()
    {
        var orders = new[]
        {
            Order(PracticeOrderSide.Buy, 10m, 100m, 0),
            Order(PracticeOrderSide.Buy, 10m, 120m, 1),  // avg cost now 11
            Order(PracticeOrderSide.Sell, 20m, 250m, 2),
        };

        var state = PracticeCostBasis.Replay(orders);

        state.Quantity.ShouldBe(0m);
        state.TotalCost.ShouldBe(0m);
        state.RealizedGain.ShouldBe(30m); // 250 - 220
    }

    [Fact]
    public void Non_Filled_Orders_Are_Ignored()
    {
        var buy = Order(PracticeOrderSide.Buy, 5m, 50m, 0);
        var openSell = Order(PracticeOrderSide.Sell, 5m, 60m, 1);
        openSell.State = PracticeOrderState.Open;

        var state = PracticeCostBasis.Replay([buy, openSell]);

        state.Quantity.ShouldBe(5m);
        state.TotalCost.ShouldBe(50m);
        state.RealizedGain.ShouldBe(0m);
    }

    [Fact]
    public void Oversell_Marks_Inconsistency_And_Zeroes()
    {
        var orders = new[]
        {
            Order(PracticeOrderSide.Buy, 5m, 50m, 0),
            Order(PracticeOrderSide.Sell, 8m, 90m, 1),
        };

        var state = PracticeCostBasis.Replay(orders);

        state.Quantity.ShouldBe(0m);
        state.TotalCost.ShouldBe(0m);
        state.RealizedGain.ShouldBe(40m); // 90 - 50
        state.HasInconsistency.ShouldBeTrue();
    }

    [Fact]
    public void RealizedGainFor_Uses_State_Before_The_Sale()
    {
        var state = PracticeCostBasis.Replay([Order(PracticeOrderSide.Buy, 10m, 100m, 0)]);

        PracticeCostBasis.RealizedGainFor(state, 4m, 50m).ShouldBe(10m);
        PracticeCostBasis.RealizedGainFor(state, 10m, 130m).ShouldBe(30m);
    }
}
