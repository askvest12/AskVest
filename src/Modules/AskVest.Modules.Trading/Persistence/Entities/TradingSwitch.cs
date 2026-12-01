namespace AskVest.Modules.Trading.Persistence.Entities;

/// <summary>
/// An operator kill switch. A null InstrumentId disables real trading
/// globally; a set InstrumentId disables trading for that instrument only.
/// Engaged rows stay until released so the audit trail survives restarts.
/// </summary>
public sealed class TradingSwitch
{
    public Guid Id { get; set; }

    public string? InstrumentId { get; set; }

    public string Reason { get; set; } = string.Empty;

    public DateTimeOffset EngagedAt { get; set; }

    public DateTimeOffset? ReleasedAt { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset UpdatedAt { get; set; }
}
