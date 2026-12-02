using AskVest.SharedKernel;

namespace AskVest.Modules.Wallets.Contracts;

/// <summary>
/// The caller-scoped read surface other modules use to build activity
/// feeds. Exposes only user-meaningful fields; provider internals never
/// leave the module.
/// </summary>
public interface IWalletsActivity
{
    /// <summary>
    /// One keyset page of the user's crypto deposits, newest first.
    /// Positions resume strictly after (before, beforeId).
    /// </summary>
    Task<IReadOnlyList<WalletsActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The safe public detail for one crypto deposit. Returns null when the
    /// deposit does not exist or belongs to someone else.
    /// </summary>
    Task<WalletsActivityDetail?> GetActivityDetailAsync(
        Guid userId,
        Guid id,
        CancellationToken cancellationToken = default);
}
