namespace AskVest.Modules.Trading.Persistence.Entities;

/// <summary>
/// One mismatch found by the reconciliation job between what the issuer
/// gateway reports and what the ledger holds. Rows are append-only
/// evidence; nothing auto-corrects from them.
/// </summary>
public sealed class TradingReconciliationFinding
{
    public Guid Id { get; set; }

    public string Kind { get; set; } = string.Empty;

    public string AssetCode { get; set; } = string.Empty;

    public decimal GatewayAmount { get; set; }

    public decimal LocalAmount { get; set; }

    public decimal Delta { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
