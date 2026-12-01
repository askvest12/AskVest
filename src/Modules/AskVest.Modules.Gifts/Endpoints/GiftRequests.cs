namespace AskVest.Modules.Gifts.Endpoints;

public sealed record CreateGiftRequest(
    string Kind,
    Guid? TokenId,
    string? AssetCode,
    decimal Amount,
    string RecipientEmail,
    string? Message);

public sealed record ClaimGiftRequest(string ClaimCode);
