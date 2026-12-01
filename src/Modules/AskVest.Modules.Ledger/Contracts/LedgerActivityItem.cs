namespace AskVest.Modules.Ledger.Contracts;

/// <summary>
/// One journal as an activity-feed row: the journal's identity and reason
/// plus the user's net cash-equivalent amount. Amount and currency are null
/// when the journal moved no cash-equivalent asset.
/// </summary>
public sealed record LedgerActivityItem(
    Guid JournalId,
    DateTimeOffset PostedAt,
    string ReasonCode,
    string ReferenceType,
    Guid? ReferenceId,
    decimal? Amount,
    string? Currency);
