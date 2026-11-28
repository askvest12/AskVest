namespace AskVest.Modules.Funding.Persistence.Entities;

/// <summary>
/// One provider deposit intent: the user asked to fund an exact amount and
/// holds one-time payment details until the provider reports a terminal
/// state. The linked deposit row in funding.deposits remains the money
/// record; this row carries the intent lifecycle and polling reference.
/// </summary>
public sealed class FundingDepositIntent
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Currency { get; set; } = string.Empty;

    /// <summary>The amount the user asked to deposit, in currency units.</summary>
    public decimal Amount { get; set; }

    public string ProviderKey { get; set; } = string.Empty;

    /// <summary>The reference sent to the provider; unique across intents.</summary>
    public string ProviderReference { get; set; } = string.Empty;

    /// <summary>The provider-side deposit object id once the intent exists.</summary>
    public string ProviderDepositId { get; set; } = string.Empty;

    /// <summary>Opaque payment details shown to the user verbatim.</summary>
    public string InstructionJson { get; set; } = string.Empty;

    /// <summary>open while the provider may still report a state; closed on terminal.</summary>
    public string State { get; set; } = "open";

    public string? DetailCode { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
