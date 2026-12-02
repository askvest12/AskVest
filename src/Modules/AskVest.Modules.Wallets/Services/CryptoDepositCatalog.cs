using AskVest.Modules.Wallets.Configuration;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Wallets.Services;

/// <summary>
/// Read model over the crypto deposit asset catalog plus the rate used at
/// credit time. A diagnostics override can move a single asset's rate so
/// off-peg and missing-rate paths can be exercised without a market feed.
/// </summary>
internal sealed class CryptoDepositCatalog(IOptions<CryptoDepositOptions> options)
{
    private readonly Dictionary<string, decimal> _rateOverrides = new(StringComparer.Ordinal);
    private readonly object _rateLock = new();

    public CryptoDepositOptions Settings => options.Value;

    public bool TryResolve(string chainId, string contract, out CryptoDepositNetworkOption? network, out CryptoDepositAssetOption? asset)
    {
        foreach (var candidate in options.Value.Assets)
        {
            foreach (var candidateNetwork in candidate.Networks)
            {
                if (string.Equals(candidateNetwork.ChainId, chainId, StringComparison.Ordinal)
                    && string.Equals(candidateNetwork.Contract, contract, StringComparison.Ordinal))
                {
                    network = candidateNetwork;
                    asset = candidate;
                    return true;
                }
            }
        }

        network = null;
        asset = null;
        return false;
    }

    public CryptoDepositAssetOption? FindAsset(string symbol)
        => options.Value.Assets.FirstOrDefault(
            asset => string.Equals(asset.Symbol, symbol, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The effective USD rate for an asset: an override wins, then the
    /// configured rate. Stablecoins with no configured rate fall back to par.
    /// </summary>
    public decimal? RateFor(CryptoDepositAssetOption asset)
    {
        lock (_rateLock)
        {
            if (_rateOverrides.TryGetValue(asset.Symbol, out var overridden))
            {
                return overridden;
            }
        }

        return asset.UsdRate ?? (asset.IsStablecoin ? 1m : null);
    }

    public string RateSourceFor(CryptoDepositAssetOption asset)
        => _rateOverrides.ContainsKey(asset.Symbol) ? "override" : asset.UsdRateSource;

    /// <summary>
    /// Diagnostic hook: forces the USD rate for one asset. Null clears the
    /// override. Only reachable through the diagnostics probe endpoints.
    /// </summary>
    public void SetRateOverride(string symbol, decimal? rate)
    {
        lock (_rateLock)
        {
            if (rate is null)
            {
                _rateOverrides.Remove(symbol);
            }
            else
            {
                _rateOverrides[symbol] = rate.Value;
            }
        }
    }

    /// <summary>
    /// Computes the USD amount and hold reason for a resolved pair. Returns
    /// null when the deposit can credit; otherwise the detail code to hold on.
    /// </summary>
    public (decimal? UsdAmount, decimal? Rate, string? RateSource, string? HoldReason) Convert(
        CryptoDepositAssetOption asset,
        decimal quantity)
    {
        var rate = RateFor(asset);
        if (rate is null)
        {
            return (null, null, null, "rate_unavailable");
        }

        if (asset.IsStablecoin)
        {
            var tolerance = options.Value.StablecoinParTolerance;
            if (Math.Abs(rate.Value - 1m) > tolerance)
            {
                return (null, rate.Value, RateSourceFor(asset), "rate_off_peg");
            }

            return (quantity, 1m, RateSourceFor(asset), null);
        }

        return (quantity * rate.Value, rate.Value, RateSourceFor(asset), null);
    }
}
