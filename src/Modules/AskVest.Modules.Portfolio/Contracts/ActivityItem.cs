namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// One row of the unified activity feed. Id is the opaque feed identifier
/// used by the detail endpoint ("kind:guid"). Type is one of deposit,
/// withdrawal, conversion, trade, practice_credit, practice_reset,
/// dividend, fee, adjustment, corporate_action or other. Status uses the
/// normalized vocabulary pending, open, completed, failed, cancelled,
/// reversed or expired. Amount is signed for ledger-sourced rows and a
/// positive magnitude for entity-sourced rows; Side carries buy/sell for
/// trades. ReferenceId is the underlying record id for support lookups.
/// </summary>
public sealed record ActivityItem(
    string Id,
    string Type,
    string Status,
    DateTimeOffset At,
    string Title,
    decimal? Amount,
    string? Currency,
    string? InstrumentId,
    string? Symbol,
    string? Side,
    string ReferenceId);
