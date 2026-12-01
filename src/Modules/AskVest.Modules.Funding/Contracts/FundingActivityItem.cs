namespace AskVest.Modules.Funding.Contracts;

/// <summary>
/// One user-visible funding event for activity feeds. Kind is one of
/// deposit, deposit_intent, withdrawal or conversion. Status is the
/// normalized lifecycle state; Amount and Currency describe the primary
/// figure (deposits: received amount, withdrawals: total debited,
/// conversions: source amount, intents: expected amount).
/// </summary>
public sealed record FundingActivityItem(
    string Kind,
    Guid Id,
    DateTimeOffset At,
    string Status,
    decimal Amount,
    string Currency,
    string? DetailCode);
