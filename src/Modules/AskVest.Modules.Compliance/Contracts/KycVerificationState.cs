namespace AskVest.Modules.Compliance.Contracts;

/// <summary>
/// The caller's identity verification state as other modules and the app
/// see it. Status is one of not_started, in_review, approved, rejected or
/// expired; RejectionCode carries the provider's coarse reason category
/// when the status is rejected. No personal data is ever part of this
/// record.
/// </summary>
public sealed record KycVerificationState(
    string Status,
    string? RejectionCode,
    int AttemptsUsed,
    int AttemptsRemaining,
    DateTimeOffset? DecidedAt,
    DateTimeOffset? ExpiresAt)
{
    /// <summary>True only for a live approval; expired approvals report false.</summary>
    public bool IsApproved => Status == "approved";
}
