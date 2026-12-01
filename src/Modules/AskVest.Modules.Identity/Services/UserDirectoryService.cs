using AskVest.Modules.Identity.Contracts;
using AskVest.Modules.Identity.Crypto;
using AskVest.Modules.Identity.Domain.Enums;
using AskVest.Modules.Identity.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Identity.Services;

public sealed class UserDirectoryService(IdentityDbContext db) : IUserDirectory
{
    public async Task<UserAccountSnapshot?> FindAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var account = await db.Users
            .Where(u => u.Id == userId)
            .Select(u => new { u.Status, u.EmailVerifiedAt, u.CreatedAt })
            .FirstOrDefaultAsync(cancellationToken);
        return account is null
            ? null
            : new UserAccountSnapshot(
                account.Status == UserStatus.Active,
                account.EmailVerifiedAt is not null,
                account.Status == UserStatus.Anonymized,
                account.CreatedAt);
    }

    public async Task<Guid?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken = default)
    {
        var normalized = EmailNormalizer.Normalize(email);
        if (normalized.IsFailure)
        {
            return null;
        }

        return await db.Users
            .Where(u => u.NormalizedEmail == normalized.Value && u.Status == UserStatus.Active)
            .Select(u => (Guid?)u.Id)
            .FirstOrDefaultAsync(cancellationToken);
    }

    public async Task<bool> VerifyEmailOwnershipAsync(Guid userId, string email, CancellationToken cancellationToken = default)
    {
        var normalized = EmailNormalizer.Normalize(email);
        if (normalized.IsFailure)
        {
            return false;
        }

        return await db.Users
            .AnyAsync(
                u => u.Id == userId
                    && u.NormalizedEmail == normalized.Value
                    && u.Status == UserStatus.Active
                    && u.EmailVerifiedAt != null,
                cancellationToken);
    }
}
