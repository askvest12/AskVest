namespace AskVest.Modules.Wallets.Services;

/// <summary>
/// The caller's deposit instruction for one crypto asset and network pair,
/// ready to render as copy-paste details or a payment link.
/// </summary>
internal sealed record CryptoDepositAddress(
    string Asset,
    string AssetName,
    string Network,
    string NetworkName,
    string Address,
    string? Memo,
    string MinDeposit,
    int RequiredConfirmations,
    string EtaText,
    string? PaymentLinkFormat,
    IReadOnlyList<string> Warnings,
    string UsdRate,
    string? PriceUsd);
