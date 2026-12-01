namespace AskVest.Modules.Funding.Contracts;

/// <summary>
/// Safe public detail for a funding activity item. Contains only fields a
/// user may see: amounts, currencies, state, timestamps and detail codes.
/// Provider references, terms hashes, beneficiary bank details, journal
/// ids and idempotency keys are deliberately absent.
/// </summary>
public sealed record FundingActivityDetail(
    string Kind,
    Guid Id,
    string Status,
    DateTimeOffset At,
    decimal? Amount,
    string? Currency,
    decimal? SecondaryAmount,
    string? SecondaryCurrency,
    decimal? FeeAmount,
    string? DetailCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset? UpdatedAt);
