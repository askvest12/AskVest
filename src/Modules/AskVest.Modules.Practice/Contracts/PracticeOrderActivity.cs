namespace AskVest.Modules.Practice.Contracts;

/// <summary>
/// The cross-module view of a practice order for activity surfaces.
/// ActivityAt is the moment the order last changed state meaningfully:
/// fill time, else cancel time, else creation time.
/// </summary>
public sealed record PracticeOrderActivity(
    Guid OrderId,
    string InstrumentId,
    string? AssetCode,
    string Side,
    string Type,
    string State,
    decimal? RequestedAmount,
    decimal? RequestedQuantity,
    bool SellAll,
    decimal? StopPrice,
    decimal? FilledQuantity,
    decimal? FillPrice,
    decimal? CashAmount,
    decimal? Fee,
    DateTimeOffset CreatedAt,
    DateTimeOffset? FilledAt,
    DateTimeOffset? CancelledAt,
    DateTimeOffset ActivityAt);
