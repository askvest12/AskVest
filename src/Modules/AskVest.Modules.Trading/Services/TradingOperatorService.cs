using AskVest.Modules.Trading.Contracts;
using AskVest.Modules.Trading.Persistence;
using AskVest.Modules.Trading.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Trading.Services;

/// <summary>
/// Runtime kill switches and the operator reconciliation read surface.
/// Switches live in the database so an operator can halt trading without a
/// deployment; engaged rows keep their audit trail until released.
/// </summary>
internal sealed class TradingOperatorService(TradingDbContext db, TimeProvider timeProvider)
    : ITradingOperator
{
    public async Task<Result> EngageKillSwitchAsync(
        string? instrumentId, string reason, CancellationToken cancellationToken = default)
    {
        var trimmedInstrument = string.IsNullOrWhiteSpace(instrumentId) ? null : instrumentId.Trim();
        var trimmedReason = reason.Trim();
        if (trimmedReason.Length == 0 || trimmedReason.Length > 256)
        {
            return Result.Failure(new Error(
                ErrorCodes.ValidationFailed,
                "A kill switch reason of 1 to 256 characters is required.",
                ErrorType.Validation));
        }

        var now = timeProvider.GetUtcNow();
        var active = await db.Switches
            .Where(tradingSwitch => tradingSwitch.InstrumentId == trimmedInstrument
                && tradingSwitch.ReleasedAt == null)
            .ToListAsync(cancellationToken);
        if (active.Count > 0)
        {
            return Result.Failure(new Error(
                ErrorCodes.ResourceConflict,
                "A kill switch is already engaged for this scope.",
                ErrorType.Conflict));
        }

        db.Switches.Add(new TradingSwitch
        {
            Id = Guid.CreateVersion7(),
            InstrumentId = trimmedInstrument,
            Reason = trimmedReason,
            EngagedAt = now,
            CreatedAt = now,
            UpdatedAt = now,
        });
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<Result> ReleaseKillSwitchAsync(
        string? instrumentId, CancellationToken cancellationToken = default)
    {
        var trimmedInstrument = string.IsNullOrWhiteSpace(instrumentId) ? null : instrumentId.Trim();
        var active = await db.Switches
            .Where(tradingSwitch => tradingSwitch.InstrumentId == trimmedInstrument
                && tradingSwitch.ReleasedAt == null)
            .ToListAsync(cancellationToken);
        if (active.Count == 0)
        {
            return Result.Failure(new Error(
                ErrorCodes.ResourceNotFound,
                "No engaged kill switch exists for this scope.",
                ErrorType.NotFound));
        }

        var now = timeProvider.GetUtcNow();
        foreach (var tradingSwitch in active)
        {
            tradingSwitch.ReleasedAt = now;
            tradingSwitch.UpdatedAt = now;
        }

        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }

    public async Task<IReadOnlyList<TradingKillSwitchState>> ListKillSwitchesAsync(
        CancellationToken cancellationToken = default)
        => await db.Switches.AsNoTracking()
            .OrderByDescending(tradingSwitch => tradingSwitch.EngagedAt)
            .Select(tradingSwitch => new TradingKillSwitchState(
                tradingSwitch.Id,
                tradingSwitch.InstrumentId,
                tradingSwitch.Reason,
                tradingSwitch.EngagedAt,
                tradingSwitch.ReleasedAt))
            .ToListAsync(cancellationToken);

    public async Task<IReadOnlyList<TradingReconciliationFindingItem>> GetReconciliationFindingsAsync(
        int limit, CancellationToken cancellationToken = default)
    {
        var capped = Math.Clamp(limit, 1, 200);
        return await db.ReconciliationFindings.AsNoTracking()
            .OrderByDescending(finding => finding.CreatedAt)
            .ThenByDescending(finding => finding.Id)
            .Take(capped)
            .Select(finding => new TradingReconciliationFindingItem(
                finding.Id,
                finding.Kind,
                finding.AssetCode,
                finding.GatewayAmount,
                finding.LocalAmount,
                finding.Delta,
                finding.CreatedAt))
            .ToListAsync(cancellationToken);
    }

    /// <summary>
    /// Returns the engaged switch reason when trading is halted for the
    /// instrument, or null when trading may proceed. A global switch blocks
    /// every instrument.
    /// </summary>
    internal async Task<string?> EngagedReasonAsync(
        string? instrumentId, CancellationToken cancellationToken)
    {
        var global = await db.Switches.AsNoTracking()
            .AnyAsync(tradingSwitch => tradingSwitch.InstrumentId == null
                && tradingSwitch.ReleasedAt == null, cancellationToken);
        if (global)
        {
            return "global";
        }

        if (instrumentId is not null
            && await db.Switches.AsNoTracking()
                .AnyAsync(tradingSwitch => tradingSwitch.InstrumentId == instrumentId
                    && tradingSwitch.ReleasedAt == null, cancellationToken))
        {
            return "instrument";
        }

        return null;
    }
}
