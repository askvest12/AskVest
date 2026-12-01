using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Domain;
using Shouldly;
using Xunit;

namespace AskVest.UnitTests.Portfolio;

public sealed class PortfolioFlowsTests
{
    private static readonly DateTimeOffset T0 = new(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);

    private static readonly IReadOnlySet<string> CashAssets = new HashSet<string>(StringComparer.Ordinal)
    {
        "USD",
        "USDC",
    };

    private static LedgerMovement Movement(
        Guid journalId,
        string reason,
        string assetCode,
        decimal amount,
        string referenceType = "account",
        Guid? referenceId = null,
        DateTimeOffset? postedAt = null)
        => new(journalId, postedAt ?? T0, reason, referenceType, referenceId, assetCode, amount);

    private static decimal Net(
        IReadOnlyList<LedgerMovement> movements,
        DateTimeOffset from = default,
        DateTimeOffset? to = null)
        => PortfolioFlows.NetExternal(movements, CashAssets, from, to ?? T0.AddDays(10));

    [Fact]
    public void Deposit_And_Withdrawal_Count_As_External_Flows()
    {
        var deposit = Guid.CreateVersion7();
        var withdrawal = Guid.CreateVersion7();
        var movements = new List<LedgerMovement>
        {
            Movement(deposit, LedgerReasonCodes.Deposit, "USD", 1000m),
            Movement(deposit, LedgerReasonCodes.Deposit, "USD", 0m),
            Movement(withdrawal, LedgerReasonCodes.Withdrawal, "USD", -400m),
        };

        Net(movements).ShouldBe(600m);
    }

    [Fact]
    public void Trades_Grants_And_Token_Movements_Are_Not_Cash_Flows()
    {
        var buy = Guid.CreateVersion7();
        var grant = Guid.CreateVersion7();
        var tokenDeposit = Guid.CreateVersion7();
        var nairaDeposit = Guid.CreateVersion7();
        var movements = new List<LedgerMovement>
        {
            Movement(buy, LedgerReasonCodes.TradeBuy, "TOK", 10m),
            Movement(buy, LedgerReasonCodes.TradeBuy, "USD", -500m),
            Movement(grant, LedgerReasonCodes.PracticeCreditGrant, "USD", 250m),
            // A token deposit is not a cash flow even though the reason matches.
            Movement(tokenDeposit, LedgerReasonCodes.Deposit, "TOK", 5m),
            // Fiat outside the cash-equivalent set never enters the total, so
            // it must not enter the flow math either.
            Movement(nairaDeposit, LedgerReasonCodes.Deposit, "NGN", 1600000m),
        };

        Net(movements).ShouldBe(250m);
    }

    [Fact]
    public void Reversal_Of_A_Deposit_Cancels_The_Flow()
    {
        var deposit = Guid.CreateVersion7();
        var reversal = Guid.CreateVersion7();
        var movements = new List<LedgerMovement>
        {
            Movement(deposit, LedgerReasonCodes.Deposit, "USD", 1000m),
            Movement(reversal, LedgerReasonCodes.Reversal, "USD", -1000m,
                referenceType: "journal", referenceId: deposit),
        };

        Net(movements).ShouldBe(0m);
    }

    [Fact]
    public void Window_Excludes_Flows_Outside_It()
    {
        var early = Guid.CreateVersion7();
        var late = Guid.CreateVersion7();
        var movements = new List<LedgerMovement>
        {
            Movement(early, LedgerReasonCodes.Deposit, "USD", 1000m, postedAt: T0),
            Movement(late, LedgerReasonCodes.Deposit, "USD", 500m, postedAt: T0.AddDays(2)),
        };

        Net(movements, from: T0.AddDays(1)).ShouldBe(500m);
    }

    [Fact]
    public void Practice_Reset_Is_Detected_Only_Inside_The_Window()
    {
        var reset = Guid.CreateVersion7();
        var movements = new List<LedgerMovement>
        {
            Movement(reset, LedgerReasonCodes.PracticeReset, "USD", -9000m, postedAt: T0.AddDays(1)),
        };

        PortfolioFlows.HasPracticeResetInWindow(movements, T0, T0.AddDays(2)).ShouldBeTrue();
        PortfolioFlows.HasPracticeResetInWindow(movements, T0.AddDays(2), T0.AddDays(3)).ShouldBeFalse();
    }
}
