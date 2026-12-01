namespace AskVest.Modules.Gifts.Contracts;

/// <summary>
/// One user-visible gift event for activity feeds. Kind is always "gift".
/// Direction is "sent" when the user gave the gift and "received" when the
/// user got it. Status is the gift lifecycle state; Amount and Currency
/// describe the gifted figure (cash amount or token quantity on AssetCode).
/// </summary>
public sealed record GiftActivityItem(
    string Kind,
    Guid Id,
    DateTimeOffset At,
    string Status,
    string Direction,
    decimal Amount,
    string Currency,
    string? InstrumentId);
