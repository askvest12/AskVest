namespace AskVest.Modules.Identity.Contracts;

/// <summary>
/// Read-only view of an account's standing for other modules. Exposes no
/// credentials or personal data.
/// </summary>
public sealed record UserAccountSnapshot(
    bool IsActive,
    bool EmailVerified,
    bool IsAnonymized = false,
    DateTimeOffset CreatedAt = default);

/// <summary>
/// Confirms whether a user id exists and reports its active and verified
/// state. Returns null when no account exists for the id.
/// </summary>
public interface IUserDirectory
{
    Task<UserAccountSnapshot?> FindAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Resolves an email address to an active account id, or null when no
    /// active account owns it. The address is normalized internally; the
    /// result never exposes the stored address.
    /// </summary>
    Task<Guid?> FindUserIdByEmailAsync(string email, CancellationToken cancellationToken = default);

    /// <summary>
    /// True when the account's verified sign-in email matches the supplied
    /// address after normalization. Used for gift claim binding.
    /// </summary>
    Task<bool> VerifyEmailOwnershipAsync(Guid userId, string email, CancellationToken cancellationToken = default);
}
