namespace AskVest.Modules.Funding.Contracts;

/// <summary>
/// The caller-scoped read surface other modules use to build activity
/// feeds. Exposes only user-meaningful fields: provider keys, references,
/// terms hashes, beneficiary internals and idempotency keys never leave
/// the module.
/// </summary>
public interface IFundingActivity
{
    /// <summary>
    /// One keyset page of the user's funding events merged across deposits,
    /// open deposit intents, withdrawals and conversions, newest first.
    /// Positions resume strictly after (before, beforeId). When kinds is
    /// non-null only those kinds appear.
    /// </summary>
    Task<IReadOnlyList<FundingActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        IReadOnlyCollection<string>? kinds,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The safe public detail for one funding activity item. Returns null
    /// when the item does not exist or belongs to someone else.
    /// </summary>
    Task<FundingActivityDetail?> GetActivityDetailAsync(
        Guid userId,
        string kind,
        Guid id,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the user has at least one credited (completed) deposit.
    /// Reversed, quarantined, pending and failed deposits do not count.
    /// Used by the onboarding checklist; nothing client-supplied can set it.
    /// </summary>
    Task<bool> HasCreditedDepositAsync(Guid userId, CancellationToken cancellationToken = default);
}
