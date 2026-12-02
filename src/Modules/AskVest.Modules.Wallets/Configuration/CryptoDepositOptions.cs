using System.Collections.ObjectModel;
using AskVest.Modules.Wallets.Custody;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Wallets.Configuration;

/// <summary>
/// Crypto deposit asset catalog: the pairs a user may send crypto to and the
/// conversion terms applied when the deposit finalizes. Rates are
/// configuration behind a provider seam; a null rate means the asset cannot
/// be priced and deposits stay held rather than guessing.
/// </summary>
public sealed class CryptoDepositOptions
{
    public const string SectionName = "Wallets:CryptoDeposits";

    /// <summary>
    /// USD cash asset code credited after conversion.
    /// </summary>
    public string CashAssetCode { get; set; } = "USD";

    /// <summary>
    /// Ledger scale of the cash asset; must match the seeded asset row.
    /// </summary>
    public int CashAssetScale { get; set; } = 6;

    /// <summary>
    /// Sentinel token contract value meaning the chain's native asset.
    /// </summary>
    public const string NativeContract = "native";

    /// <summary>
    /// Absolute deviation from 1.00 allowed before a stablecoin deposit is
    /// held instead of credited at par.
    /// </summary>
    public decimal StablecoinParTolerance { get; set; } = 0.02m;

    /// <summary>
    /// Rate source label recorded on every conversion, such as "config" or
    /// "marketdata". Kept free-form so providers can name themselves.
    /// </summary>
    public Collection<CryptoDepositAssetOption> Assets { get; } = [];

    public static IValidateOptions<CryptoDepositOptions> Validator { get; }
        = new CryptoDepositOptionsValidator();

    private sealed class CryptoDepositOptionsValidator : IValidateOptions<CryptoDepositOptions>
    {
        public ValidateOptionsResult Validate(string? name, CryptoDepositOptions options)
        {
            var failures = new List<string>();
            void Check(bool condition, string message)
            {
                if (!condition)
                {
                    failures.Add(message);
                }
            }

            Check(options.CashAssetCode.Length is >= 1 and <= 16,
                "Wallets:CryptoDeposits:CashAssetCode must be 1 to 16 characters.");
            Check(options.CashAssetScale is >= 0 and <= 18,
                "Wallets:CryptoDeposits:CashAssetScale must be between 0 and 18.");
            Check(options.StablecoinParTolerance is >= 0m and <= 0.5m,
                "Wallets:CryptoDeposits:StablecoinParTolerance must be between 0 and 0.5.");

            var seenAssets = new HashSet<string>(StringComparer.Ordinal);
            var seenPairs = new HashSet<string>(StringComparer.Ordinal);
            foreach (var asset in options.Assets)
            {
                Check(!string.IsNullOrWhiteSpace(asset.Symbol),
                    "CryptoDeposits assets require a Symbol.");
                Check(seenAssets.Add(asset.Symbol),
                    $"CryptoDeposits has a duplicate asset symbol '{asset.Symbol}'.");
                Check(asset.Name.Length <= 128, "CryptoDeposits asset names must be at most 128 characters.");
                Check(asset.PriceUsd > 0m,
                    $"CryptoDeposits asset '{asset.Symbol}' needs a positive PriceUsd.");
                Check(asset.UsdRate is null or > 0m,
                    $"CryptoDeposits asset '{asset.Symbol}' UsdRate must be positive when set.");
                Check(asset.UsdRateSource.Length <= 64,
                    $"CryptoDeposits asset '{asset.Symbol}' rate source must be at most 64 characters.");
                Check(asset.Networks.Count > 0,
                    $"CryptoDeposits asset '{asset.Symbol}' requires at least one network.");

                foreach (var network in asset.Networks)
                {
                    Check(!string.IsNullOrWhiteSpace(network.ChainId),
                        $"CryptoDeposits asset '{asset.Symbol}' networks require a ChainId.");
                    Check(network.MinDeposit >= 0m,
                        $"CryptoDeposits asset '{asset.Symbol}' min deposit must not be negative.");
                    Check(network.RequiredConfirmations >= 0,
                        $"CryptoDeposits asset '{asset.Symbol}' required confirmations must not be negative.");
                    Check(network.EtaText.Length <= 64,
                        $"CryptoDeposits asset '{asset.Symbol}' eta text must be at most 64 characters.");
                    Check(network.DisplayName.Length <= 64,
                        $"CryptoDeposits asset '{asset.Symbol}' display name must be at most 64 characters.");
                    Check(seenPairs.Add($"{asset.Symbol}|{network.ChainId}|{network.Contract}"),
                        $"CryptoDeposits has a duplicate pair for '{asset.Symbol}' on '{network.ChainId}'.");
                }
            }

            return failures.Count == 0
                ? ValidateOptionsResult.Success
                : ValidateOptionsResult.Fail(failures);
        }
    }
}

/// <summary>
/// One depositable crypto asset and its price. Networks carry the per-chain
/// contract, minimums, confirmation policy and user-facing copy.
/// </summary>
public sealed class CryptoDepositAssetOption
{
    public string Symbol { get; set; } = string.Empty;

    public string Name { get; set; } = string.Empty;

    public Uri? IconUrl { get; set; }

    /// <summary>
    /// USD price shown on catalog rows. For stablecoins this is the par price.
    /// </summary>
    public decimal PriceUsd { get; set; }

    /// <summary>
    /// Whether the asset is treated as a stablecoin for par tolerance checks.
    /// </summary>
    public bool IsStablecoin { get; set; }

    /// <summary>
    /// Conversion rate to the cash asset at credit time, in USD per unit.
    /// Null means the asset cannot currently be priced; deposits stay held.
    /// </summary>
    public decimal? UsdRate { get; set; }

    /// <summary>
    /// Provider label recorded on conversions, such as "config" or
    /// "marketdata". Required when UsdRate is set.
    /// </summary>
    public string UsdRateSource { get; set; } = "config";

    public Collection<CryptoDepositNetworkOption> Networks { get; } = [];
}

/// <summary>
/// One supported chain for a crypto deposit asset. Contract is the token
/// contract address reported by custody, or CryptoDepositOptions.NativeContract
/// for the chain's native asset.
/// </summary>
public sealed class CryptoDepositNetworkOption
{
    public string ChainId { get; set; } = string.Empty;

    /// <summary>
    /// Token contract address as custody reports it, or "native" for the
    /// chain's native asset.
    /// </summary>
    public string Contract { get; set; } = CryptoDepositOptions.NativeContract;

    public string DisplayName { get; set; } = string.Empty;

    /// <summary>
    /// Minimum deposit in asset units; below this the deposit is held.
    /// </summary>
    public decimal MinDeposit { get; set; }

    /// <summary>
    /// Confirmations required before credit; informational, finality is
    /// still decided by the custody provider.
    /// </summary>
    public int RequiredConfirmations { get; set; } = 1;

    /// <summary>
    /// User-facing arrival estimate, such as "a few minutes".
    /// </summary>
    public string EtaText { get; set; } = string.Empty;

    /// <summary>
    /// Optional payment-link template for external senders, using
    /// {address} and {memo} placeholders.
    /// </summary>
    public string? PaymentLinkFormat { get; set; }

    /// <summary>
    /// User-facing warnings shown before sending, such as memo reminders.
    /// </summary>
    public Collection<string> Warnings { get; } = [];

    /// <summary>
    /// When false the pair is listed but not depositable.
    /// </summary>
    public bool Enabled { get; set; } = true;
}
