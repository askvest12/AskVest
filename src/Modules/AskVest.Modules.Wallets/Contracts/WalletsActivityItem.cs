namespace AskVest.Modules.Wallets.Contracts;

/// <summary>
/// One user-visible crypto deposit event for activity feeds. Kind is
/// "crypto_deposit". Status is the normalized lifecycle state: detected,
/// confirming, credited, held or rejected. Amount and Currency describe the
/// credited figure when known, otherwise the received asset quantity.
/// </summary>
public sealed record WalletsActivityItem(
    string Kind,
    Guid Id,
    DateTimeOffset At,
    string Status,
    decimal Amount,
    string Currency,
    string? AssetSymbol,
    string? ChainId,
    string? DetailCode);
