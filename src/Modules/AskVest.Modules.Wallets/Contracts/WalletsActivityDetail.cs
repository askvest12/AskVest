namespace AskVest.Modules.Wallets.Contracts;

/// <summary>
/// Safe public detail for a crypto deposit activity item. Contains only
/// fields a user may see: quantities, conversion terms, state and
/// timestamps. Provider ids, sender addresses and journal ids stay inside
/// the module.
/// </summary>
public sealed record WalletsActivityDetail(
    string Kind,
    Guid Id,
    string Status,
    DateTimeOffset At,
    decimal? Quantity,
    string? AssetSymbol,
    string? ChainId,
    decimal? UsdAmount,
    string? Rate,
    string? RateSource,
    int? Confirmations,
    int? RequiredConfirmations,
    string? DetailCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);
