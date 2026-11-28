using System.Text.Json.Serialization;

namespace AskVest.Modules.Funding.Providers;

/// <summary>Wire shapes for the Yara external API. Field names are snake_case per the provider contract.</summary>
internal sealed class YaraWallet
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("label")]
    public string? Label { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("destinations")]
    public List<YaraWalletDestination> Destinations { get; set; } = [];
}

internal sealed class YaraWalletDestination
{
    [JsonPropertyName("id")]
    public string Id { get; set; } = string.Empty;

    [JsonPropertyName("chain")]
    public string Chain { get; set; } = string.Empty;

    [JsonPropertyName("address")]
    public string Address { get; set; } = string.Empty;

    [JsonPropertyName("status")]
    public string? Status { get; set; }
}

internal sealed class YaraPage<T>
{
    [JsonPropertyName("items")]
    public List<T> Items { get; set; } = [];

    [JsonPropertyName("page")]
    public int Page { get; set; }

    [JsonPropertyName("total_pages")]
    public int TotalPages { get; set; }
}

internal sealed class YaraDeposit
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("wallet_id")]
    public string? WalletId { get; set; }

    [JsonPropertyName("asset")]
    public string? Asset { get; set; }

    [JsonPropertyName("chain")]
    public string? Chain { get; set; }

    [JsonPropertyName("amount")]
    public string? Amount { get; set; }

    [JsonPropertyName("amount_usd")]
    public string? AmountUsd { get; set; }

    [JsonPropertyName("fee_usd")]
    public string? FeeUsd { get; set; }

    [JsonPropertyName("net_amount_usd")]
    public string? NetAmountUsd { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("tx_hash")]
    public string? TxHash { get; set; }

    [JsonPropertyName("from_address")]
    public string? FromAddress { get; set; }

    [JsonPropertyName("to_address")]
    public string? ToAddress { get; set; }

    [JsonPropertyName("created_at")]
    public string? CreatedAt { get; set; }
}

internal sealed class YaraTransfer
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("reference")]
    public string? Reference { get; set; }

    [JsonPropertyName("recipient_id")]
    public string? RecipientId { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("funding_method")]
    public string? FundingMethod { get; set; }
}

internal sealed class YaraBalance
{
    [JsonPropertyName("available")]
    public string? Available { get; set; }

    [JsonPropertyName("currency")]
    public string? Currency { get; set; }

    [JsonPropertyName("reserved")]
    public string? Reserved { get; set; }

    [JsonPropertyName("pending_deposits")]
    public string? PendingDeposits { get; set; }
}

internal sealed class YaraTransferQuote
{
    [JsonPropertyName("id")]
    public string? Id { get; set; }

    [JsonPropertyName("status")]
    public string? Status { get; set; }

    [JsonPropertyName("expires_at")]
    public string? ExpiresAt { get; set; }
}

internal sealed record YaraWalletRequest(
    [property: JsonPropertyName("label")] string Label);

internal sealed record YaraAmountRequest(
    [property: JsonPropertyName("value")] string Value,
    [property: JsonPropertyName("currency")] string Currency);

internal sealed record YaraFundingSourceRequest(
    [property: JsonPropertyName("method")] string Method);

internal sealed record YaraQuoteRequest(
    [property: JsonPropertyName("recipient_id")] string RecipientId,
    [property: JsonPropertyName("amount")] YaraAmountRequest Amount,
    [property: JsonPropertyName("funding_source")] YaraFundingSourceRequest FundingSource);

internal sealed record YaraTransferRequest(
    [property: JsonPropertyName("quote_id")] string QuoteId,
    [property: JsonPropertyName("reference")] string Reference);
