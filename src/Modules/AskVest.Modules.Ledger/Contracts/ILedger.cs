using AskVest.SharedKernel;

namespace AskVest.Modules.Ledger.Contracts;

public interface ILedger
{
    Task<Result<LedgerJournal>> PostJournalAsync(PostJournalRequest request, CancellationToken cancellationToken = default);

    Task<Result<LedgerJournal>> ReverseJournalAsync(string idempotencyKey, Guid journalId, CancellationToken cancellationToken = default);

    Task<Result<IReadOnlyList<LedgerBalance>>> GetBalancesAsync(Guid userId, Book book, CancellationToken cancellationToken = default);

    Task<PageResult<LedgerMovement>> GetMovementsAsync(
        Guid userId,
        Book book,
        int limit,
        string? cursor,
        CancellationToken cancellationToken = default);

    Task<AssetKind?> GetAssetKindAsync(string assetCode, CancellationToken cancellationToken = default);

    /// <summary>Returns the registered kind and scale, or null when unregistered.</summary>
    Task<LedgerAssetInfo?> GetAssetInfoAsync(string assetCode, CancellationToken cancellationToken = default);

    /// <summary>
    /// Journal-level activity rows for the feed: one row per journal the user
    /// participated in, newest first, keyset-paged on (postedAt, journalId).
    /// When reasonInclude is non-null only those reason codes appear; otherwise
    /// excludeReasons is applied. Cash-equivalent asset codes decide which
    /// journal lines contribute to the reported amount.
    /// </summary>
    Task<IReadOnlyList<LedgerActivityItem>> GetActivityJournalsAsync(
        Guid userId,
        Book book,
        IReadOnlySet<string>? reasonInclude,
        IReadOnlySet<string> excludeReasons,
        IReadOnlySet<string> cashAssets,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// The user's net movement rows for one journal, for activity detail.
    /// Returns null when the journal does not exist or belongs to someone else.
    /// </summary>
    Task<IReadOnlyList<LedgerMovement>?> GetJournalMovementsAsync(
        Guid userId,
        Book book,
        Guid journalId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// User ids with any journal activity in the book, used by scheduled
    /// per-user jobs such as portfolio snapshots.
    /// </summary>
    Task<Result<IReadOnlyList<Guid>>> GetActiveUserIdsAsync(Book book, CancellationToken cancellationToken = default);

    /// <summary>
    /// Per-asset totals across user available, user held and system fees
    /// accounts in the given book. Used by the wallets reserves check to
    /// compare ledger ownership with custody holdings.
    /// </summary>
    Task<Result<IReadOnlyList<LedgerAssetTotal>>> GetAssetTotalsAsync(
        Book book,
        CancellationToken cancellationToken = default);

    Task<Result> RegisterAssetAsync(string code, AssetKind kind, int scale, CancellationToken cancellationToken = default);
}
