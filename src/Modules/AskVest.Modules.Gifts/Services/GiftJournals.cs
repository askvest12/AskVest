using AskVest.Modules.Gifts.Persistence.Entities;
using AskVest.Modules.Ledger.Contracts;

namespace AskVest.Modules.Gifts.Services;

/// <summary>
/// Journal construction for gifts. Creation holds the asset on the sender;
/// claim moves the hold to the recipient's available balance in one
/// journal; expiry and cancel release the hold back to the sender. Every
/// journal posts inside the caller's transaction scope.
/// </summary>
internal static class GiftJournals
{
    private const string ReferenceType = "gift";

    public static PostJournalRequest Hold(Guid giftId, Guid senderUserId, string assetCode, decimal amount)
        => new(
            $"gift:{giftId:N}:hold",
            Book.Real,
            LedgerReasonCodes.GiftHold,
            ReferenceType,
            giftId,
            [
                new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, senderUserId), assetCode, -amount),
                new LedgerLine(LedgerAccounts.UserHeld(Book.Real, senderUserId), assetCode, amount),
            ]);

    public static PostJournalRequest Claim(Guid giftId, Gift gift)
        => new(
            $"gift:{giftId:N}:claim",
            Book.Real,
            LedgerReasonCodes.GiftClaim,
            ReferenceType,
            giftId,
            [
                new LedgerLine(LedgerAccounts.UserHeld(Book.Real, gift.SenderUserId), gift.AssetCode, -gift.Amount),
                new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, gift.RecipientUserId), gift.AssetCode, gift.Amount),
            ]);

    public static PostJournalRequest Release(Guid giftId, Gift gift)
        => new(
            $"gift:{giftId:N}:release",
            Book.Real,
            LedgerReasonCodes.GiftRelease,
            ReferenceType,
            giftId,
            [
                new LedgerLine(LedgerAccounts.UserHeld(Book.Real, gift.SenderUserId), gift.AssetCode, -gift.Amount),
                new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, gift.SenderUserId), gift.AssetCode, gift.Amount),
            ]);
}
