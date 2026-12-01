namespace AskVest.Modules.Gifts.Services;

public sealed record GiftSummary(
    Guid Id,
    string Kind,
    string AssetCode,
    Guid? TokenId,
    decimal Amount,
    string? Message,
    string Status,
    string Direction,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? ResolvedAt,
    DateTimeOffset CreatedAt);
