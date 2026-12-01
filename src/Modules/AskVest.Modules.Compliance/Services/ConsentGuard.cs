using AskVest.Modules.Compliance.Configuration;
using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Compliance.Domain;
using AskVest.Modules.Compliance.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Compliance.Services;

/// <summary>
/// Checks explicit document-type acceptance for callers that need more
/// than the route eligibility policies, such as per-instrument purchase
/// requirements. Only current configured versions count; a superseded
/// acceptance never satisfies the guard.
/// </summary>
internal sealed class ConsentGuard(
    ComplianceDbContext db,
    IOptions<ComplianceOptions> options) : IConsentGuard
{
    public async Task<Result> EnsureAcceptedAsync(
        Guid userId,
        IReadOnlyCollection<string> documentTypes,
        CancellationToken cancellationToken = default)
    {
        if (documentTypes.Count == 0)
        {
            return Result.Success();
        }

        var configured = options.Value.Documents
            .GroupBy(document => document.Type, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.Ordinal);
        var acceptedKeys = (await db.ConsentRecords.AsNoTracking()
                .Where(c => c.UserId == userId)
                .Select(c => c.DocumentType + "@" + c.Version)
                .ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

        var missing = documentTypes
            .Distinct(StringComparer.Ordinal)
            .Where(type => !configured.TryGetValue(type, out var document)
                || !acceptedKeys.Contains(EligibilityEvaluator.ConsentKey(document.Type, document.Version)))
            .ToList();
        if (missing.Count == 0)
        {
            return Result.Success();
        }

        return Result.Failure(new Error(
            ErrorCodes.ComplianceNotEligible,
            "Required disclosures have not been accepted.",
            ErrorType.Forbidden,
            missing.Select(type => new ValidationFailure(
                "consent_required",
                $"Accept the current document: {type}.")).ToList()));
    }
}
