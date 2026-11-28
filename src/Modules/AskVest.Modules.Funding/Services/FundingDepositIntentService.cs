using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Funding.Configuration;
using AskVest.Modules.Funding.Persistence;
using AskVest.Modules.Funding.Persistence.Entities;
using AskVest.Modules.Funding.Providers;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Funding.Services;

/// <summary>
/// Deposit intents for providers whose rails are per-deposit rather than a
/// standing instruction (for example a single-use virtual account per
/// amount). The intent row carries the provider reference used for status
/// polling; the deposit row created through the shared pipeline remains
/// the money record.
/// </summary>
internal sealed class FundingDepositIntentService(
    FundingDbContext db,
    FundingProviderRegistry providers,
    FundingAccountService accounts,
    IComplianceEligibility eligibility,
    IOptions<FundingOptions> options,
    TimeProvider timeProvider)
{
    public async Task<Result<IReadOnlyList<FundingDepositIntent>>> ListAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var rows = await db.DepositIntents.AsNoTracking()
            .Where(row => row.UserId == userId)
            .OrderByDescending(row => row.CreatedAt)
            .Take(50)
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<FundingDepositIntent>>(rows);
    }

    public async Task<Result<FundingDepositIntent>> GetAsync(
        Guid userId,
        Guid intentId,
        CancellationToken cancellationToken)
    {
        var row = await db.DepositIntents.AsNoTracking()
            .FirstOrDefaultAsync(
                candidate => candidate.UserId == userId && candidate.Id == intentId,
                cancellationToken);
        return row is null
            ? Result.Failure<FundingDepositIntent>(FundingResults.NotFound("deposit_intent"))
            : Result.Success(row);
    }

    /// <summary>
    /// Creates a deposit intent for an exact amount. The funding account is
    /// ensured first so provider deposit reports resolve back to the user;
    /// the provider call happens before the row commits, and a provider
    /// reference unique index guards concurrent creates.
    /// </summary>
    public async Task<Result<FundingDepositIntent>> CreateAsync(
        Guid userId,
        string currency,
        decimal amount,
        CancellationToken cancellationToken)
    {
        var code = currency?.Trim().ToUpperInvariant() ?? string.Empty;
        var option = options.Value.Currencies.FirstOrDefault(
            candidate => string.Equals(candidate.Code, code, StringComparison.Ordinal));
        if (option is null)
        {
            return Result.Failure<FundingDepositIntent>(
                FundingResults.NotAvailable("method_unsupported"));
        }

        var country = await eligibility.GetEffectiveCountryAsync(userId, cancellationToken);
        if (country is null || !option.Countries.Contains(country, StringComparer.Ordinal))
        {
            return Result.Failure<FundingDepositIntent>(
                FundingResults.NotAvailable("method_unsupported_for_country"));
        }

        if (amount <= 0m
            || amount < option.DepositMinimum
            || amount > option.DepositMaximum)
        {
            return Result.Failure<FundingDepositIntent>(
                FundingResults.LimitExceeded("amount_out_of_range"));
        }

        var accountResult = await accounts.CreateAccountAsync(userId, code, cancellationToken);
        if (accountResult.IsFailure)
        {
            return Result.Failure<FundingDepositIntent>(accountResult.Error!);
        }

        if (!providers.TryGet(option.Provider, out var provider)
            || provider is not IFundingDepositIntents intents)
        {
            return Result.Failure<FundingDepositIntent>(
                FundingResults.NotAvailable("deposit_intent_unsupported"));
        }

        FundingDepositIntentResult intent;
        try
        {
            intent = await intents.CreateDepositIntentAsync(
                accountResult.Value.ProviderReference,
                Guid.CreateVersion7().ToString("N"),
                code,
                amount,
                cancellationToken);
        }
        catch (FundingProviderException exception)
        {
            return Result.Failure<FundingDepositIntent>(
                FundingAccountService.MapProviderFailure(exception));
        }

        var now = timeProvider.GetUtcNow();
        var row = new FundingDepositIntent
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Currency = code,
            Amount = amount,
            ProviderKey = provider.Key,
            ProviderReference = intent.Reference,
            ProviderDepositId = intent.ProviderDepositId,
            InstructionJson = intent.InstructionJson,
            State = "open",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.DepositIntents.Add(row);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success(row);
    }
}
