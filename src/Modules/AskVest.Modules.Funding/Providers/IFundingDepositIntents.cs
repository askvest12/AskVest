namespace AskVest.Modules.Funding.Providers;

/// <summary>
/// Optional provider capability for intent-based deposits: the user funds a
/// specific amount through provider-issued one-time payment details instead
/// of a standing account. Providers without this interface keep the
/// instruction-plus-polling model.
/// </summary>
public interface IFundingDepositIntents
{
    /// <summary>
    /// Creates a deposit intent for an exact amount. accountReference is the
    /// funding account provider reference the deposit must resolve back to;
    /// intentKey is unique per intent so provider-side dedupe stays possible.
    /// </summary>
    Task<FundingDepositIntentResult> CreateDepositIntentAsync(
        string accountReference,
        string intentKey,
        string currency,
        decimal amount,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Reads the current state of an intent by the reference returned from
    /// <see cref="CreateDepositIntentAsync"/>. Returns null when the provider
    /// does not know the reference.
    /// </summary>
    Task<FundingDepositItem?> GetDepositIntentAsync(
        string reference,
        CancellationToken cancellationToken = default);
}
