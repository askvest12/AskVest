namespace AskVest.Modules.Gifts.Contracts;

/// <summary>
/// The caller-scoped read surface other modules use to build activity feeds.
/// Exposes only user-meaningful fields: claim codes, recipient emails,
/// idempotency keys and counterparty identities never leave the module.
/// </summary>
public interface IGiftsActivity
{
    /// <summary>
    /// One keyset page of the user's gift events, newest first. Positions
    /// resume strictly after (before, beforeId).
    /// </summary>
    Task<IReadOnlyList<GiftActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The safe public detail for one gift activity item. Returns null when
    /// the gift does not exist or the user is neither sender nor recipient.
    /// </summary>
    Task<GiftActivityDetail?> GetActivityDetailAsync(
        Guid userId,
        Guid id,
        CancellationToken cancellationToken = default);
}
