using AskVest.Modules.Trading.Domain;

namespace AskVest.Modules.Trading.Gateway;

/// <summary>
/// The token reference handed to the gateway: catalog identity only. The
/// gateway maps it to whatever venue it serves; the module never parses an
/// address or names a chain family.
/// </summary>
public sealed record GatewayTokenReference(
    Guid TokenId,
    string InstrumentId,
    string ChainId,
    string CanonicalAddress,
    string Caip19,
    string Symbol,
    int Decimals,
    string LedgerAssetCode);

/// <summary>
/// A firm quote request. A buy carries the settlement amount; a sell carries
/// the token quantity (sell-all is resolved to a quantity before the call).
/// </summary>
public sealed record GatewayQuoteRequest(
    GatewayTokenReference Token,
    OrderSide Side,
    decimal? Amount,
    decimal? Quantity,
    string SettlementAsset);

/// <summary>
/// The gateway's firm quote. The gateway quote id is internal only and is
/// never exposed through the API.
/// </summary>
public sealed record GatewayQuote(
    string GatewayQuoteId,
    decimal Price,
    decimal Quantity,
    decimal GrossAmount,
    decimal GatewayFee,
    string SettlementAsset,
    DateTimeOffset ExpiresAt);

/// <summary>
/// An order submission. <paramref name="OurReference"/> is our order id and
/// doubles as the gateway idempotency key.
/// </summary>
public sealed record GatewaySubmitRequest(
    string OurReference,
    string GatewayQuoteId,
    GatewayTokenReference Token,
    OrderSide Side,
    decimal Quantity,
    decimal Price,
    decimal GrossAmount,
    decimal GatewayFee,
    decimal Total,
    string SettlementAsset);

public enum GatewaySubmitKind
{
    Acknowledged,
    Rejected,
    Unknown,
}

public sealed record GatewaySubmitResult(
    GatewaySubmitKind Kind,
    string? GatewayReference,
    string? ReasonCode);

public enum GatewayStatusKind
{
    Pending,
    Filled,
    Rejected,
    NotFound,
    Unavailable,
}

public sealed record GatewayOrderStatus(
    GatewayStatusKind Kind,
    GatewayFillTerms? Fill,
    string? ReasonCode);

/// <summary>
/// One token position the gateway reports for the venue account: the
/// catalog token id and the net quantity held on behalf of users.
/// </summary>
public sealed record GatewayPosition(Guid TokenId, decimal Quantity);

/// <summary>
/// One settlement-currency balance the gateway reports: net cash it holds
/// or owes across all submitted orders.
/// </summary>
public sealed record GatewayCashBalance(string AssetCode, decimal Amount);

/// <summary>
/// The gateway's view of venue holdings used by reconciliation. Positions
/// cover tokens; cash covers settlement assets. Both are aggregate across
/// users because the gateway sees one venue account.
/// </summary>
public sealed record GatewayPositionsSnapshot(
    IReadOnlyList<GatewayPosition> Positions,
    IReadOnlyList<GatewayCashBalance> Cash);
