using AskVest.Modules.Ledger.Contracts;

namespace AskVest.Modules.Portfolio.Domain;

/// <summary>
/// Contribution math for portfolio performance: money that enters or leaves
/// the account from outside (deposits, withdrawals, grants) is not a return.
/// Trade journals are internal cash-to-asset conversions and never count.
/// Reversal journals classify by the reason of the journal they reverse
/// because their amounts already carry the mirrored sign.
/// </summary>
internal static class PortfolioFlows
{
    private static readonly HashSet<string> ExternalReasons = new(StringComparer.Ordinal)
    {
        LedgerReasonCodes.Deposit,
        LedgerReasonCodes.Withdrawal,
        LedgerReasonCodes.DepositReversal,
        LedgerReasonCodes.PracticeCreditGrant,
    };

    /// <summary>
    /// Net external cash flow in (fromExclusive, toInclusive]: positive when
    /// money entered the account, negative when it left. Only assets that
    /// count toward the portfolio total qualify, so a deposit in a currency
    /// the book does not value cannot distort the change figure.
    /// </summary>
    public static decimal NetExternal(
        IReadOnlyList<LedgerMovement> movements,
        IReadOnlySet<string> cashAssets,
        DateTimeOffset fromExclusive,
        DateTimeOffset toInclusive)
    {
        var journals = GroupJournals(movements);
        var reasonByJournal = journals.ToDictionary(
            journal => journal.Key,
            journal => journal.Value.ReasonCode,
            StringComparer.Ordinal);

        var net = 0m;
        foreach (var (journalId, journal) in journals)
        {
            if (journal.PostedAt <= fromExclusive || journal.PostedAt > toInclusive)
            {
                continue;
            }

            if (!IsExternal(journal.ReasonCode, journal.ReferenceType, journal.ReferenceId, reasonByJournal))
            {
                continue;
            }

            net += journal.Rows
                .Where(row => cashAssets.Contains(row.AssetCode))
                .Sum(row => row.Amount);
        }

        return PortfolioRounding.RoundCost(net);
    }

    /// <summary>
    /// True when a practice reset journal sits inside the window. A reset
    /// moves both cash and positions to system accounts, so contribution math
    /// cannot adjust for it and callers must not report a change figure.
    /// </summary>
    public static bool HasPracticeResetInWindow(
        IReadOnlyList<LedgerMovement> movements,
        DateTimeOffset fromExclusive,
        DateTimeOffset toInclusive)
    {
        foreach (var journal in GroupJournals(movements).Values)
        {
            if (journal.PostedAt > fromExclusive
                && journal.PostedAt <= toInclusive
                && journal.ReasonCode == LedgerReasonCodes.PracticeReset)
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsExternal(
        string reasonCode,
        string referenceType,
        Guid? referenceId,
        Dictionary<string, string> reasonByJournal)
    {
        if (ExternalReasons.Contains(reasonCode))
        {
            return true;
        }

        return reasonCode == LedgerReasonCodes.Reversal
            && string.Equals(referenceType, "journal", StringComparison.Ordinal)
            && referenceId is { } originalId
            && reasonByJournal.TryGetValue(originalId.ToString(), out var originalReason)
            && ExternalReasons.Contains(originalReason);
    }

    private static Dictionary<string, JournalRows> GroupJournals(IReadOnlyList<LedgerMovement> movements)
    {
        var journals = new Dictionary<string, JournalRows>(StringComparer.Ordinal);
        foreach (var movement in movements)
        {
            var key = movement.JournalId.ToString();
            if (!journals.TryGetValue(key, out var journal))
            {
                journal = new JournalRows(movement.PostedAt, movement.ReasonCode, movement.ReferenceType, movement.ReferenceId);
                journals[key] = journal;
            }

            journal.Rows.Add(movement);
            if (movement.PostedAt < journal.PostedAt)
            {
                journal.PostedAt = movement.PostedAt;
            }
        }

        return journals;
    }

    private sealed class JournalRows(
        DateTimeOffset postedAt,
        string reasonCode,
        string referenceType,
        Guid? referenceId)
    {
        public DateTimeOffset PostedAt { get; set; } = postedAt;

        public string ReasonCode { get; } = reasonCode;

        public string ReferenceType { get; } = referenceType;

        public Guid? ReferenceId { get; } = referenceId;

        public List<LedgerMovement> Rows { get; } = [];
    }
}
