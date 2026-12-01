using AskVest.Modules.Compliance.Configuration;
using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Compliance.Domain.Enums;
using AskVest.Modules.Compliance.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Compliance.Services;

/// <summary>
/// Reads the stored verification state and enforces the approved-only rule
/// for real-money actions. Status is derived, never stored: an approval past
/// its ExpiresAt reports expired.
/// </summary>
internal sealed class RealMoneyGuard(
    ComplianceDbContext db,
    IOptions<ComplianceOptions> options,
    TimeProvider timeProvider) : IRealMoneyGuard
{
    public const string StatusNotStarted = "not_started";
    public const string StatusInReview = "in_review";
    public const string StatusApproved = "approved";
    public const string StatusRejected = "rejected";
    public const string StatusExpired = "expired";

    public async Task<KycVerificationState> GetVerificationStateAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var profile = await db.ComplianceProfiles.AsNoTracking()
            .Where(p => p.UserId == userId)
            .Select(p => new
            {
                p.KycStatus,
                p.RejectionCode,
                p.AttemptsUsed,
                p.DecidedAt,
                p.ExpiresAt,
            })
            .FirstOrDefaultAsync(cancellationToken);

        var now = timeProvider.GetUtcNow();
        var status = profile?.KycStatus switch
        {
            null or KycStatus.NotStarted => StatusNotStarted,
            KycStatus.InReview => StatusInReview,
            KycStatus.Rejected => StatusRejected,
            KycStatus.Approved => profile.ExpiresAt <= now ? StatusExpired : StatusApproved,
            _ => StatusNotStarted,
        };

        return new KycVerificationState(
            status,
            status == StatusRejected ? profile!.RejectionCode : null,
            profile?.AttemptsUsed ?? 0,
            Math.Max(0, options.Value.Kyc.MaxAttempts - (profile?.AttemptsUsed ?? 0)),
            profile?.DecidedAt,
            profile?.ExpiresAt);
    }

    public async Task<Result> EnsureIdentityVerifiedAsync(
        Guid userId,
        CancellationToken cancellationToken = default)
    {
        var state = await GetVerificationStateAsync(userId, cancellationToken);
        if (state.Status == StatusApproved)
        {
            return Result.Success();
        }

        return Result.Failure(new Error(
            ErrorCodes.ComplianceIdentityVerificationRequired,
            "Identity verification must be approved before real-money actions.",
            ErrorType.Forbidden,
            [new ValidationFailure("kyc_status", state.Status)]));
    }
}
