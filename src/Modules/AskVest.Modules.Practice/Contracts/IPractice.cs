namespace AskVest.Modules.Practice.Contracts;

/// <summary>
/// Read-only practice account status for other modules. Phase 8 consumes this
/// for portfolio views; it never exposes ledger internals.
/// </summary>
public interface IPractice
{
    Task<PracticeAccountInfo> GetAccountInfoAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<IReadOnlyList<PracticeOrderSummary>> GetOrdersSinceAsync(
        Guid userId,
        DateTimeOffset since,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyDictionary<string, string>> GetInstrumentIdsForAssetCodesAsync(
        IReadOnlyList<string> assetCodes,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One keyset page of the user's orders for activity feeds, newest
    /// ActivityAt first. Positions resume strictly after (before, beforeId).
    /// </summary>
    Task<IReadOnlyList<PracticeOrderActivity>> GetOrderActivityPageAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// One order for activity detail. Returns null when the order does not
    /// exist or belongs to someone else.
    /// </summary>
    Task<PracticeOrderActivity?> GetOrderActivityAsync(
        Guid userId,
        Guid orderId,
        CancellationToken cancellationToken = default);
}
