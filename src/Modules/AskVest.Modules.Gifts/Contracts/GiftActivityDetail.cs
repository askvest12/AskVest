namespace AskVest.Modules.Gifts.Contracts;

/// <summary>
/// The safe public detail for one gift activity item. Counterparty identity
/// is never exposed: Direction tells the caller which side they are on.
/// </summary>
public sealed record GiftActivityDetail(
    string Kind,
    Guid Id,
    DateTimeOffset At,
    DateTimeOffset CreatedAt,
    string Status,
    string Direction,
    decimal Amount,
    string Currency,
    string? InstrumentId,
    string? Symbol,
    string? Message,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ResolvedAt);
