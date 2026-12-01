using AskVest.SharedKernel;

namespace AskVest.Modules.Compliance.Contracts;

/// <summary>
/// The consent guard Phase 12 calls before a real-money purchase. Unlike
/// the route eligibility policies it checks an explicit document list, so
/// per-instrument requirements (the tokenized risk document and that
/// issuer's terms, conventionally typed issuer_terms:{issuerId}) can be
/// enforced without making them globally required. Documents scoped
/// RequiredFor "purchase" never appear in eligibility blockers.
/// </summary>
public interface IConsentGuard
{
    /// <summary>
    /// Succeeds when the caller has accepted the current configured
    /// version of every listed document type. A type with no configured
    /// document counts as missing: acceptance cannot be verified, so the
    /// action is refused. Failures carry compliance.not_eligible with one
    /// detail per missing type.
    /// </summary>
    Task<Result> EnsureAcceptedAsync(
        Guid userId,
        IReadOnlyCollection<string> documentTypes,
        CancellationToken cancellationToken = default);
}
