using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Trading.Configuration;
using AskVest.Modules.Trading.Gateway;
using AskVest.Modules.Trading.Persistence;
using AskVest.Modules.Trading.Persistence.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Trading.Services;

/// <summary>
/// Compares the issuer gateway's aggregate positions and settlement cash
/// against local records. Token positions reconcile against ledger asset
/// totals (tokens only enter through trading); cash reconciles against the
/// net executed-order settlement deltas. Every mismatch is stored as a
/// finding; nothing auto-corrects.
/// </summary>
internal sealed class TradingReconciliationService(
    TradingDbContext db,
    GatewayRegistry gateways,
    ICatalog catalog,
    ILedger ledger,
    IOptions<TradingOptions> options,
    TimeProvider timeProvider,
    ILogger<TradingReconciliationService> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        var gatewayKeys = await db.Orders.AsNoTracking()
            .Select(order => order.GatewayKey)
            .Distinct()
            .ToListAsync(cancellationToken);
        var resolved = gatewayKeys
            .Select(key => (Key: key, Resolved: gateways.TryResolve(key, out var gateway) ? gateway : null))
            .Where(pair => pair.Resolved is not null)
            .Select(pair => (pair.Key, Gateway: pair.Resolved!))
            .ToList();
        if (resolved.Count == 0)
        {
            return;
        }

        var snapshots = new List<GatewayPositionsSnapshot>();
        foreach (var (_, gateway) in resolved)
        {
            snapshots.Add(await gateway.GetPositionsSnapshotAsync(cancellationToken));
        }

        var executed = await db.Orders.AsNoTracking()
            .Where(order => order.State == Domain.OrderState.Executed)
            .Select(order => new
            {
                order.TokenId,
                order.SettlementAsset,
                order.Side,
                order.Quantity,
                order.Total,
            })
            .ToListAsync(cancellationToken);

        var localPositions = new Dictionary<Guid, decimal>();
        var localCash = new Dictionary<string, decimal>(StringComparer.Ordinal);
        foreach (var order in executed)
        {
            var sign = order.Side == Domain.OrderSide.Buy ? 1m : -1m;
            localPositions[order.TokenId] = localPositions.GetValueOrDefault(order.TokenId)
                + sign * order.Quantity;
            localCash[order.SettlementAsset] = localCash.GetValueOrDefault(order.SettlementAsset)
                - sign * order.Total;
        }

        var gatewayTokenIds = snapshots
            .SelectMany(snapshot => snapshot.Positions.Select(position => position.TokenId))
            .ToHashSet();
        var tokenIds = localPositions.Keys.Concat(gatewayTokenIds).ToList();
        var assetByToken = new Dictionary<Guid, string>();
        foreach (var tokenId in tokenIds)
        {
            var token = await catalog.FindTokenAsync(tokenId, cancellationToken);
            if (token is not null)
            {
                assetByToken[tokenId] = token.LedgerAssetCode;
            }
        }

        var ledgerTotals = await ledger.GetAssetTotalsAsync(Book.Real, cancellationToken);
        if (ledgerTotals.IsFailure)
        {
            logger.LogWarning("Ledger asset totals unavailable for trading reconciliation.");
            return;
        }

        var ledgerByAsset = ledgerTotals.Value.ToDictionary(
            total => total.AssetCode, total => total.Total, StringComparer.Ordinal);

        var findings = new List<TradingReconciliationFinding>();
        var now = timeProvider.GetUtcNow();
        var recentCutoff = now.AddHours(-24);
        var recent = await db.ReconciliationFindings.AsNoTracking()
            .Where(finding => finding.CreatedAt >= recentCutoff)
            .Select(finding => new
            {
                finding.Kind,
                finding.AssetCode,
                finding.GatewayAmount,
                finding.LocalAmount,
            })
            .ToListAsync(cancellationToken);
        var seen = recent
            .Select(finding => (finding.Kind, finding.AssetCode, finding.GatewayAmount, finding.LocalAmount))
            .ToHashSet();

        foreach (var snapshot in snapshots)
        {
            var gatewayPositions = snapshot.Positions
                .GroupBy(position => position.TokenId)
                .ToDictionary(group => group.Key, group => group.Sum(position => position.Quantity));
            var gatewayCash = snapshot.Cash
                .GroupBy(balance => balance.AssetCode, StringComparer.Ordinal)
                .ToDictionary(group => group.Key, group => group.Sum(balance => balance.Amount), StringComparer.Ordinal);

            foreach (var tokenId in gatewayPositions.Keys
                .Concat(localPositions.Keys)
                .Where(assetByToken.ContainsKey)
                .Distinct())
            {
                var assetCode = assetByToken[tokenId];
                var gatewayQty = gatewayPositions.GetValueOrDefault(tokenId);
                var ledgerQty = ledgerByAsset.GetValueOrDefault(assetCode);
                if (gatewayQty != ledgerQty
                    && seen.Add(("position", assetCode, gatewayQty, ledgerQty)))
                {
                    findings.Add(Finding("position", assetCode, gatewayQty, ledgerQty, now));
                }
            }

            foreach (var assetCode in gatewayCash.Keys
                .Concat(localCash.Keys)
                .Distinct(StringComparer.Ordinal))
            {
                var gatewayAmount = gatewayCash.GetValueOrDefault(assetCode);
                var localAmount = localCash.GetValueOrDefault(assetCode);
                if (gatewayAmount != localAmount
                    && seen.Add(("cash", assetCode, gatewayAmount, localAmount)))
                {
                    findings.Add(Finding("cash", assetCode, gatewayAmount, localAmount, now));
                }
            }
        }

        if (findings.Count > 0)
        {
            db.ReconciliationFindings.AddRange(findings);
            await db.SaveChangesAsync(cancellationToken);
            logger.LogWarning(
                "Trading reconciliation recorded {Count} discrepancies.", findings.Count);
        }
    }

    /// <summary>
    /// Deletes findings older than the retention window except the newest
    /// per (kind, asset), so the current mismatch state stays visible.
    /// </summary>
    public async Task<int> RunRetentionAsync(CancellationToken cancellationToken)
    {
        var cutoff = timeProvider.GetUtcNow()
            .AddDays(-options.Value.FindingsRetentionDays);
        return await db.Database.ExecuteSqlAsync($"""
            DELETE FROM trading.reconciliation_findings AS finding
            WHERE finding.created_at < {cutoff}
              AND finding.id <> (
                  SELECT latest.id
                  FROM trading.reconciliation_findings AS latest
                  WHERE latest.kind = finding.kind
                    AND latest.asset_code = finding.asset_code
                  ORDER BY latest.created_at DESC, latest.id DESC
                  LIMIT 1)
            """, cancellationToken);
    }

    private static TradingReconciliationFinding Finding(
        string kind, string assetCode, decimal gatewayAmount, decimal localAmount, DateTimeOffset now)
        => new()
        {
            Id = Guid.CreateVersion7(),
            Kind = kind,
            AssetCode = assetCode,
            GatewayAmount = gatewayAmount,
            LocalAmount = localAmount,
            Delta = gatewayAmount - localAmount,
            CreatedAt = now,
        };
}
