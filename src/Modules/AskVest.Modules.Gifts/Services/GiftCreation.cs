using AskVest.Modules.Gifts.Persistence.Entities;

namespace AskVest.Modules.Gifts.Services;

/// <summary>
/// The created gift plus its claim code. The code is returned exactly once;
/// only its hash is stored, so it can never be recovered later.
/// </summary>
public sealed record GiftCreation(Gift Gift, string ClaimCode);
