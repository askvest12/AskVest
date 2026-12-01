using System.Security.Cryptography;
using System.Text;
using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Gifts.Configuration;
using AskVest.Modules.Gifts.Persistence;
using AskVest.Modules.Gifts.Persistence.Entities;
using AskVest.Modules.Identity.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Notifications.Contracts;
using AskVest.Platform;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Gifts.Services;

/// <summary>
/// Gift lifecycle: create holds the asset on the sender, claim moves the
/// hold to the addressed recipient in one journal, cancel and expiry
/// release it back. The claim code is stored only as a SHA-256 hash and
/// failed attempts are counted per gift.
/// </summary>
public sealed class GiftService(
    GiftsDbContext db,
    ILedger ledger,
    ICatalog catalog,
    IUserDirectory directory,
    IRealMoneyGuard realMoneyGuard,
    INotifications notifications,
    ITransactionScope scope,
    IOptions<GiftOptions> options,
    TimeProvider timeProvider,
    ILogger<GiftService> logger)
{
    private const string KindCash = "cash";
    private const string KindToken = "token";
    private const string StatusPending = "pending";
    private const string StatusClaimed = "claimed";
    private const string StatusExpired = "expired";
    private const string StatusCancelled = "cancelled";

    public async Task<Result<GiftCreation>> CreateAsync(
        Guid senderUserId,
        string kind,
        Guid? tokenId,
        string? assetCode,
        decimal amount,
        string recipientEmail,
        string? message,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        if (amount <= 0m)
        {
            return Result.Failure<GiftCreation>(new Error(
                ErrorCodes.ValidationFailed, "The gift amount must be positive.", ErrorType.Validation));
        }

        var normalizedKind = kind?.Trim().ToLowerInvariant();
        string resolvedAssetCode;
        Guid? resolvedTokenId = null;
        string? resolvedInstrumentId = null;
        if (normalizedKind == KindCash)
        {
            var code = assetCode?.Trim().ToUpperInvariant() ?? string.Empty;
            var assetKind = await ledger.GetAssetKindAsync(code, cancellationToken);
            if (assetKind is null || assetKind == AssetKind.Token)
            {
                return Result.Failure<GiftCreation>(new Error(
                    ErrorCodes.LedgerAssetUnknown,
                    "The gift asset is not a supported cash asset.",
                    ErrorType.Validation));
            }

            if (amount > options.Value.MaxCashAmount)
            {
                return LimitExceeded<GiftCreation>();
            }

            resolvedAssetCode = code;
        }
        else if (normalizedKind == KindToken)
        {
            if (tokenId is null)
            {
                return Result.Failure<GiftCreation>(new Error(
                    ErrorCodes.ValidationFailed, "A token id is required for a token gift.", ErrorType.Validation));
            }

            var token = await catalog.FindTokenAsync(tokenId.Value, cancellationToken);
            if (token is null)
            {
                return Result.Failure<GiftCreation>(new Error(
                    ErrorCodes.ResourceNotFound, "The token was not found.", ErrorType.NotFound));
            }

            if (amount > options.Value.MaxTokenQuantity)
            {
                return LimitExceeded<GiftCreation>();
            }

            resolvedAssetCode = token.LedgerAssetCode;
            resolvedTokenId = token.Id;
            resolvedInstrumentId = token.InstrumentId;
        }
        else
        {
            return Result.Failure<GiftCreation>(new Error(
                ErrorCodes.ValidationFailed, "The gift kind must be cash or token.", ErrorType.Validation));
        }

        var recipientUserId = await directory.FindUserIdByEmailAsync(recipientEmail, cancellationToken);
        if (recipientUserId is null || recipientUserId == senderUserId)
        {
            return Result.Failure<GiftCreation>(new Error(
                ErrorCodes.GiftRecipientNotFound,
                "No eligible recipient exists for that email address.",
                ErrorType.Validation));
        }

        var verified = await realMoneyGuard.EnsureIdentityVerifiedAsync(senderUserId, cancellationToken);
        if (verified.IsFailure)
        {
            return Result.Failure<GiftCreation>(verified.Error!);
        }

        var ownsScope = !scope.IsActive;
        if (ownsScope)
        {
            await scope.BeginAsync(cancellationToken);
        }

        try
        {
            await EnlistAsync(cancellationToken);
            await LockUserAsync(senderUserId, cancellationToken);

            var replay = await db.Gifts.AsNoTracking()
                .FirstOrDefaultAsync(
                    row => row.SenderUserId == senderUserId && row.IdempotencyKey == idempotencyKey,
                    cancellationToken);
            if (replay is not null)
            {
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftCreation>(new Error(
                    ErrorCodes.IdempotencyKeyReused,
                    "This idempotency key was already used for a gift.",
                    ErrorType.Conflict));
            }

            var now = timeProvider.GetUtcNow();
            var dayAgo = now.AddDays(-1);
            var pendingOutgoing = await db.Gifts.CountAsync(
                row => row.SenderUserId == senderUserId && row.Status == StatusPending,
                cancellationToken);
            if (pendingOutgoing >= options.Value.MaxPendingOutgoing)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return LimitExceeded<GiftCreation>();
            }

            var sentToday = await db.Gifts.CountAsync(
                row => row.SenderUserId == senderUserId && row.CreatedAt >= dayAgo,
                cancellationToken);
            if (sentToday >= options.Value.MaxSentPerDay)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return LimitExceeded<GiftCreation>();
            }

            var receivedToday = await db.Gifts.CountAsync(
                row => row.RecipientUserId == recipientUserId.Value && row.CreatedAt >= dayAgo,
                cancellationToken);
            if (receivedToday >= options.Value.MaxReceivedPerDay)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return LimitExceeded<GiftCreation>();
            }

            var gift = new Gift
            {
                Id = Guid.CreateVersion7(),
                SenderUserId = senderUserId,
                RecipientUserId = recipientUserId.Value,
                RecipientEmail = recipientEmail.Trim(),
                Kind = normalizedKind!,
                AssetCode = resolvedAssetCode,
                TokenId = resolvedTokenId,
                InstrumentId = resolvedInstrumentId,
                Amount = amount,
                Message = string.IsNullOrWhiteSpace(message) ? null : message.Trim(),
                Status = StatusPending,
                ClaimCodeHash = string.Empty,
                IdempotencyKey = idempotencyKey,
                CreatedAt = now,
                ExpiresAt = now.AddDays(options.Value.ExpiryDays),
            };

            var code = GenerateClaimCode();
            gift.ClaimCodeHash = HashClaimCode(code);

            var hold = await ledger.PostJournalAsync(
                GiftJournals.Hold(gift.Id, senderUserId, gift.AssetCode, gift.Amount),
                cancellationToken);
            if (hold.IsFailure)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftCreation>(hold.Error!);
            }

            db.Gifts.Add(gift);
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);

            await NotifySafelyAsync(
                recipientUserId.Value,
                "gift_sent",
                "You received a gift",
                "A gift is waiting for you. Open the app to claim it before it expires.",
                gift,
                $"gift:{gift.Id:N}:sent",
                cancellationToken);

            return Result.Success(new GiftCreation(gift, code));
        }
        catch
        {
            await RollbackAsync(ownsScope, cancellationToken);
            throw;
        }
    }

    public async Task<Result<IReadOnlyList<GiftSummary>>> ListAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        var rows = await db.Gifts.AsNoTracking()
            .Where(row => row.SenderUserId == userId || row.RecipientUserId == userId)
            .OrderByDescending(row => row.CreatedAt)
            .Take(100)
            .ToListAsync(cancellationToken);

        return Result.Success<IReadOnlyList<GiftSummary>>(
            rows.Select(row => Summary(row, userId)).ToList());
    }

    public async Task<Result<GiftSummary>> GetAsync(Guid userId, Guid giftId, CancellationToken cancellationToken)
    {
        var row = await db.Gifts.AsNoTracking()
            .FirstOrDefaultAsync(
                item => item.Id == giftId
                    && (item.SenderUserId == userId || item.RecipientUserId == userId),
                cancellationToken);
        return row is null
            ? Result.Failure<GiftSummary>(new Error(
                ErrorCodes.ResourceNotFound, "The gift was not found.", ErrorType.NotFound))
            : Result.Success(Summary(row, userId));
    }

    public async Task<Result> CancelAsync(Guid userId, Guid giftId, CancellationToken cancellationToken)
    {
        var ownsScope = !scope.IsActive;
        if (ownsScope)
        {
            await scope.BeginAsync(cancellationToken);
        }

        try
        {
            await EnlistAsync(cancellationToken);
            var gift = await LockGiftAsync(giftId, cancellationToken);
            if (gift is null || gift.SenderUserId != userId)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure(new Error(
                    ErrorCodes.ResourceNotFound, "The gift was not found.", ErrorType.NotFound));
            }

            if (gift.Status != StatusPending)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure(new Error(
                    ErrorCodes.GiftNotClaimable,
                    "Only a pending gift can be cancelled.",
                    ErrorType.Conflict));
            }

            var release = await ledger.PostJournalAsync(
                GiftJournals.Release(gift.Id, gift), cancellationToken);
            if (release.IsFailure)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure(release.Error!);
            }

            gift.Status = StatusCancelled;
            gift.ResolvedAt = timeProvider.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);

            await NotifySafelyAsync(
                gift.RecipientUserId,
                "gift_cancelled",
                "A gift was cancelled",
                "A gift addressed to you was cancelled by the sender.",
                gift,
                $"gift:{gift.Id:N}:cancelled",
                cancellationToken);
            return Result.Success();
        }
        catch
        {
            await RollbackAsync(ownsScope, cancellationToken);
            throw;
        }
    }

    public async Task<Result<GiftSummary>> ClaimAsync(
        Guid userId, string claimCode, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(claimCode))
        {
            return ClaimInvalid<GiftSummary>();
        }

        var hash = HashClaimCode(claimCode.Trim().ToUpperInvariant());
        var ownsScope = !scope.IsActive;
        if (ownsScope)
        {
            await scope.BeginAsync(cancellationToken);
        }

        try
        {
            await EnlistAsync(cancellationToken);
            var candidateId = await db.Gifts.AsNoTracking()
                .Where(row => row.ClaimCodeHash == hash)
                .Select(row => (Guid?)row.Id)
                .FirstOrDefaultAsync(cancellationToken);
            if (candidateId is null)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return ClaimInvalid<GiftSummary>();
            }

            var tracked = await LockGiftAsync(candidateId.Value, cancellationToken);
            if (tracked is null)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return ClaimInvalid<GiftSummary>();
            }

            if (tracked.SenderUserId == userId)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftSummary>(new Error(
                    ErrorCodes.GiftClaimInvalid,
                    "The sender cannot claim their own gift.",
                    ErrorType.Forbidden));
            }

            if (tracked.Status != StatusPending)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftSummary>(new Error(
                    ErrorCodes.GiftNotClaimable,
                    "This gift is no longer claimable.",
                    ErrorType.Conflict));
            }

            if (timeProvider.GetUtcNow() > tracked.ExpiresAt)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftSummary>(new Error(
                    ErrorCodes.GiftNotClaimable,
                    "This gift has expired.",
                    ErrorType.Conflict));
            }

            if (tracked.ClaimAttempts >= options.Value.ClaimMaxAttempts)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftSummary>(new Error(
                    ErrorCodes.GiftClaimLocked,
                    "Too many failed claim attempts. Ask the sender to cancel and resend.",
                    ErrorType.RateLimited));
            }

            var ownsEmail = await directory.VerifyEmailOwnershipAsync(
                userId, tracked.RecipientEmail, cancellationToken);
            var state = ownsEmail
                ? await realMoneyGuard.GetVerificationStateAsync(userId, cancellationToken)
                : null;
            if (!ownsEmail || state is null || !state.IsApproved)
            {
                tracked.ClaimAttempts++;
                await db.SaveChangesAsync(cancellationToken);
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                return ClaimInvalid<GiftSummary>();
            }

            var claim = await ledger.PostJournalAsync(
                GiftJournals.Claim(tracked.Id, tracked), cancellationToken);
            if (claim.IsFailure)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                return Result.Failure<GiftSummary>(claim.Error!);
            }

            tracked.Status = StatusClaimed;
            tracked.ClaimedAt = timeProvider.GetUtcNow();
            tracked.ResolvedAt = tracked.ClaimedAt;
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);

            await NotifySafelyAsync(
                tracked.SenderUserId,
                "gift_claimed",
                "Your gift was claimed",
                "The recipient claimed your gift.",
                tracked,
                $"gift:{tracked.Id:N}:claimed",
                cancellationToken);

            return Result.Success(Summary(tracked, userId));
        }
        catch
        {
            await RollbackAsync(ownsScope, cancellationToken);
            throw;
        }
    }

    internal async Task<int> ExpireDueAsync(CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var dueIds = await db.Gifts.AsNoTracking()
            .Where(row => row.Status == StatusPending && row.ExpiresAt <= now)
            .OrderBy(row => row.ExpiresAt)
            .Select(row => row.Id)
            .Take(options.Value.ExpiryJobBatchSize)
            .ToListAsync(cancellationToken);

        var expired = 0;
        foreach (var giftId in dueIds)
        {
            var ownsScope = !scope.IsActive;
            if (ownsScope)
            {
                await scope.BeginAsync(cancellationToken);
            }

            try
            {
                await EnlistAsync(cancellationToken);
                var gift = await LockGiftAsync(giftId, cancellationToken);
                if (gift is null || gift.Status != StatusPending)
                {
                    await RollbackAsync(ownsScope, cancellationToken);
                    continue;
                }

                var release = await ledger.PostJournalAsync(
                    GiftJournals.Release(gift.Id, gift), cancellationToken);
                if (release.IsFailure)
                {
                    await RollbackAsync(ownsScope, cancellationToken);
                    logger.LogWarning(
                        "Gift {GiftId} expiry release failed with {ErrorCode}.",
                        gift.Id, release.Error?.Code);
                    continue;
                }

                gift.Status = StatusExpired;
                gift.ResolvedAt = now;
                await db.SaveChangesAsync(cancellationToken);
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                expired++;

                await NotifySafelyAsync(
                    gift.SenderUserId,
                    "gift_expired",
                    "A gift expired",
                    "A gift you sent expired before it was claimed. The value was returned to you.",
                    gift,
                    $"gift:{gift.Id:N}:expired",
                    cancellationToken);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                await RollbackAsync(ownsScope, cancellationToken);
                logger.LogWarning(exception, "Gift {GiftId} expiry failed.", giftId);
            }
        }

        return expired;
    }

    internal static string GenerateClaimCode()
    {
        Span<byte> bytes = stackalloc byte[20];
        RandomNumberGenerator.Fill(bytes);
        const string alphabet = "0123456789ABCDEFGHJKMNPQRSTVWXYZ";
        var builder = new StringBuilder(32);
        var buffer = 0;
        var bits = 0;
        foreach (var value in bytes)
        {
            buffer = (buffer << 8) | value;
            bits += 8;
            while (bits >= 5)
            {
                bits -= 5;
                builder.Append(alphabet[(buffer >> bits) & 0x1F]);
            }
        }

        if (bits > 0)
        {
            builder.Append(alphabet[(buffer << (5 - bits)) & 0x1F]);
        }

        return builder.ToString();
    }

    internal static string HashClaimCode(string code)
        => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(code)));

    private async Task<Gift?> LockGiftAsync(Guid giftId, CancellationToken cancellationToken)
    {
        await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('gifts'), hashtext({giftId.ToString("D")}))",
            cancellationToken);
        return await db.Gifts.FirstOrDefaultAsync(row => row.Id == giftId, cancellationToken);
    }

    private async Task NotifySafelyAsync(
        Guid userId, string type, string title, string body, Gift gift, string dedupeKey,
        CancellationToken cancellationToken)
    {
        try
        {
            var notice = await notifications.NotifyAsync(new NotificationRequest(
                userId,
                type,
                NotificationCategories.Gifts,
                NotificationBooks.Real,
                title,
                body,
                "Gift",
                gift.Id.ToString("N"),
                dedupeKey), cancellationToken);
            if (notice.IsFailure)
            {
                logger.LogWarning("Gift notification {Type} failed with {ErrorCode}.", type, notice.Error?.Code);
            }
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            logger.LogWarning(exception, "Gift notification {Type} threw.", type);
        }
    }

    private async Task EnlistAsync(CancellationToken cancellationToken)
    {
        if (scope.Transaction is not null)
        {
            await db.Database.UseTransactionAsync(scope.Transaction, cancellationToken);
        }
    }

    private async Task LockUserAsync(Guid userId, CancellationToken cancellationToken)
        => await db.Database.ExecuteSqlAsync(
            $"SELECT pg_advisory_xact_lock(hashtext('gifts-user'), hashtext({userId.ToString("D")}))",
            cancellationToken);

    private async Task CommitIfOwnerAsync(bool ownsScope, CancellationToken cancellationToken)
    {
        if (ownsScope)
        {
            await scope.CommitAsync(cancellationToken);
        }
    }

    private async Task RollbackAsync(bool ownsScope, CancellationToken cancellationToken)
    {
        if (ownsScope && scope.IsActive)
        {
            await scope.RollbackAsync(cancellationToken);
        }
    }

    private static GiftSummary Summary(Gift row, Guid viewerId) => new(
        row.Id,
        row.Kind,
        row.AssetCode,
        row.TokenId,
        row.Amount,
        row.Message,
        row.Status,
        row.SenderUserId == viewerId ? "sent" : "received",
        row.ExpiresAt,
        row.ClaimedAt ?? row.ResolvedAt,
        row.CreatedAt);

    private static Result<T> LimitExceeded<T>() => Result.Failure<T>(new Error(
        ErrorCodes.GiftLimitExceeded,
        "A gift limit was exceeded. Try again later.",
        ErrorType.RateLimited));

    private static Result<T> ClaimInvalid<T>() => Result.Failure<T>(new Error(
        ErrorCodes.GiftClaimInvalid,
        "The claim code is invalid or the gift is not addressed to this account.",
        ErrorType.Forbidden));
}
