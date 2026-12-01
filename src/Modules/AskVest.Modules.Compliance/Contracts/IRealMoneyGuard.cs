using AskVest.SharedKernel;

namespace AskVest.Modules.Compliance.Contracts;

/// <summary>
/// The single guard Phases 11, 12 and 15 call before any real-money action.
/// Route-level eligibility stays with the RealEligible policy; this guard
/// answers the narrower question "is identity verification approved right
/// now" for checks inside services, webhooks and jobs. A failure carries
/// compliance.identity_verification_required so clients can route the user
/// to the verify-identity step.
/// </summary>
public interface IRealMoneyGuard
{
    /// <summary>Reads the caller's verification state without side effects.</summary>
    Task<KycVerificationState> GetVerificationStateAsync(
        Guid userId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Succeeds only when the caller's verification status is approved and
    /// unexpired. Every other state fails with
    /// compliance.identity_verification_required.
    /// </summary>
    Task<Result> EnsureIdentityVerifiedAsync(
        Guid userId,
        CancellationToken cancellationToken = default);
}
