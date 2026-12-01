namespace AskVest.Modules.Portfolio.Persistence.Entities;

/// <summary>
/// One portfolio valuation point per user, book, kind and slot. Values are
/// USD totals; display currency conversion happens at read time.
/// </summary>
public sealed class PortfolioSnapshot
{
    public Guid Id { get; set; }

    public Guid UserId { get; set; }

    public string Book { get; set; } = string.Empty;

    /// <summary>"intraday" for interval slots, "eod" for end-of-day slots.</summary>
    public string Kind { get; set; } = string.Empty;

    /// <summary>Bucket start in UTC; unique per user, book, kind.</summary>
    public DateTimeOffset Slot { get; set; }

    public decimal TotalValue { get; set; }

    public decimal CashValue { get; set; }

    public decimal HoldingsValue { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
