using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Funding.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Contracts;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// Derives the onboarding checklist from the modules that own each fact:
/// the authenticated principal proves the account exists, the compliance
/// guard reports verification, funding reports credited deposits and the
/// ledger reports the first trade in either book.
/// </summary>
internal sealed class OnboardingChecklistService(
    IRealMoneyGuard moneyGuard,
    IFundingActivity fundingActivity,
    ILedger ledger)
{
    private const string StatusDone = "done";
    private const string StatusPending = "pending";
    private const string StatusLocked = "locked";

    private static readonly HashSet<string> TradeReasons = new(StringComparer.Ordinal)
    {
        LedgerReasonCodes.TradeBuy,
        LedgerReasonCodes.TradeSell,
    };

    private static readonly HashSet<string> NoReasons = new(StringComparer.Ordinal);

    public async Task<OnboardingChecklist> GetChecklistAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var verification = await moneyGuard.GetVerificationStateAsync(userId, cancellationToken);
        var identityDone = verification.IsApproved;

        var funded = identityDone
            && await fundingActivity.HasCreditedDepositAsync(userId, cancellationToken);
        var invested = await HasTradeAsync(userId, Book.Practice, cancellationToken)
            || await HasTradeAsync(userId, Book.Real, cancellationToken);

        var steps = new List<OnboardingChecklistStep>
        {
            new("create_account", StatusDone, null),
            new("verify_identity", identityDone ? StatusDone : StatusPending, 2),
            new("add_money", funded ? StatusDone : identityDone ? StatusPending : StatusLocked, null),
            new("first_investment", invested ? StatusDone : StatusPending, null),
        };

        return new OnboardingChecklist(
            steps.Count(step => step.Status == StatusDone),
            steps.Count,
            steps);
    }

    private async Task<bool> HasTradeAsync(
        Guid userId,
        Book book,
        CancellationToken cancellationToken)
    {
        var journals = await ledger.GetActivityJournalsAsync(
            userId,
            book,
            TradeReasons,
            NoReasons,
            NoReasons,
            before: null,
            beforeId: null,
            limit: 1,
            cancellationToken);
        return journals.Count > 0;
    }
}
