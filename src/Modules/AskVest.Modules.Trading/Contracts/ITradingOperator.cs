using AskVest.SharedKernel;

namespace AskVest.Modules.Trading.Contracts;

/// <summary>
/// The trading contract for operator tooling. Kill switches pause new
/// quotes and orders without a deployment; reconciliation findings report
/// gateway-versus-ledger mismatches. None of these methods is reachable
/// over HTTP.
/// </summary>
public interface ITradingOperator
{
    /// <summary>Engages the kill switch globally or for one instrument.</summary>
    Task<Result> EngageKillSwitchAsync(
        string? instrumentId, string reason, CancellationToken cancellationToken = default);

    /// <summary>Releases an engaged kill switch.</summary>
    Task<Result> ReleaseKillSwitchAsync(
        string? instrumentId, CancellationToken cancellationToken = default);

    /// <summary>Lists kill switches; a null instrument id row is the global switch.</summary>
    Task<IReadOnlyList<TradingKillSwitchState>> ListKillSwitchesAsync(
        CancellationToken cancellationToken = default);

    /// <summary>Recent gateway-versus-ledger reconciliation findings, newest first.</summary>
    Task<IReadOnlyList<TradingReconciliationFindingItem>> GetReconciliationFindingsAsync(
        int limit, CancellationToken cancellationToken = default);
}

/// <summary>One kill switch row for the operator contract.</summary>
public sealed record TradingKillSwitchState(
    Guid Id,
    string? InstrumentId,
    string Reason,
    DateTimeOffset EngagedAt,
    DateTimeOffset? ReleasedAt);

/// <summary>One reconciliation mismatch between the gateway and the ledger.</summary>
public sealed record TradingReconciliationFindingItem(
    Guid Id,
    string Kind,
    string AssetCode,
    decimal GatewayAmount,
    decimal LocalAmount,
    decimal Delta,
    DateTimeOffset CreatedAt);
