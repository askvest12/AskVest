using AskVest.Modules.Wallets.Domain;

namespace AskVest.Modules.Wallets.Persistence.Entities;

/// <summary>
/// One provider-reported deposit. UserId and TokenId stay empty when the
/// destination or token cannot be resolved; such rows are stored with a
/// reason and never credited.
/// </summary>
public sealed class Deposit
{
    public Guid Id { get; set; }

    public string ProviderKey { get; set; } = string.Empty;

    public string ProviderDepositId { get; set; } = string.Empty;

    public Guid UserId { get; set; }

    public string ChainId { get; set; } = string.Empty;

    public Guid TokenId { get; set; }

    /// <summary>
    /// The ledger asset code credited, set on credit for both catalog token
    /// and approved stablecoin deposits. Empty until credited.
    /// </summary>
    public string AssetCode { get; set; } = string.Empty;

    /// <summary>
    /// Deposit method. Wallets deposits are always "crypto"; the funding
    /// pipeline's fiat deposits carry "currency" in their own table so both
    /// paths share one activity representation.
    /// </summary>
    public string Method { get; set; } = "crypto";

    /// <summary>
    /// Crypto deposit asset symbol resolved from the asset catalog, such as
    /// "USDT". Empty for catalog token deposits.
    /// </summary>
    public string AssetSymbol { get; set; } = string.Empty;

    /// <summary>
    /// Token contract or native sentinel the provider reported.
    /// </summary>
    public string AssetContract { get; set; } = string.Empty;

    /// <summary>
    /// USD amount credited after conversion; null for token-balance deposits
    /// that credit the token itself.
    /// </summary>
    public decimal? UsdAmount { get; set; }

    /// <summary>
    /// Conversion rate applied, in USD per asset unit.
    /// </summary>
    public decimal? Rate { get; set; }

    /// <summary>
    /// Provider label for the rate, such as "config" or "marketdata".
    /// </summary>
    public string? RateSource { get; set; }

    public int Confirmations { get; set; }

    public int RequiredConfirmations { get; set; }

    public decimal Quantity { get; set; }

    public string SenderAddress { get; set; } = string.Empty;

    public string? SettlementReference { get; set; }

    public DepositState State { get; set; }

    public string? DetailCode { get; set; }

    public Guid? CreditJournalId { get; set; }

    public DateTimeOffset DetectedAt { get; set; }

    public DateTimeOffset? CreditedAt { get; set; }
}
