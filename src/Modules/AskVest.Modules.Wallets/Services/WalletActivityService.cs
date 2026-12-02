using System.Globalization;
using AskVest.Modules.Wallets.Contracts;
using AskVest.Modules.Wallets.Domain;
using AskVest.Modules.Wallets.Persistence;
using AskVest.Modules.Wallets.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Wallets.Services;

/// <summary>
/// Caller-scoped crypto deposit reads for the portfolio activity feed.
/// Only user-meaningful fields cross the contract boundary.
/// </summary>
internal sealed class WalletActivityService(WalletsDbContext db)
    : IWalletsActivity
{
    public async Task<IReadOnlyList<WalletsActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = db.Deposits.AsNoTracking()
            .Where(row => row.UserId == userId);
        if (before is not null && beforeId is not null)
        {
            query = query.Where(row =>
                row.DetectedAt < before.Value
                || (row.DetectedAt == before.Value && row.Id.CompareTo(beforeId.Value) < 0));
        }

        var rows = await query
            .OrderByDescending(row => row.DetectedAt)
            .ThenByDescending(row => row.Id)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);
        return rows.Select(Item).ToList();
    }

    public async Task<WalletsActivityDetail?> GetActivityDetailAsync(
        Guid userId,
        Guid id,
        CancellationToken cancellationToken = default)
    {
        var row = await db.Deposits.AsNoTracking()
            .FirstOrDefaultAsync(d => d.Id == id && d.UserId == userId, cancellationToken);
        return row is null ? null : Detail(row);
    }

    internal static string StatusFor(Deposit row) => row.State switch
    {
        DepositState.Pending => row.Confirmations > 0 ? "confirming" : "detected",
        DepositState.Credited => "credited",
        DepositState.Quarantined => "held",
        DepositState.Ignored => "rejected",
        _ => "detected",
    };

    private static WalletsActivityItem Item(Deposit row)
        => new(
            "crypto_deposit",
            row.Id,
            row.CreditedAt ?? row.DetectedAt,
            StatusFor(row),
            row.UsdAmount ?? row.Quantity,
            row.UsdAmount is not null ? "USD" : (row.AssetSymbol.Length > 0 ? row.AssetSymbol : "CRYPTO"),
            row.AssetSymbol.Length > 0 ? row.AssetSymbol : null,
            row.ChainId,
            row.DetailCode);

    private static WalletsActivityDetail Detail(Deposit row)
        => new(
            "crypto_deposit",
            row.Id,
            StatusFor(row),
            row.CreditedAt ?? row.DetectedAt,
            row.Quantity,
            row.AssetSymbol.Length > 0 ? row.AssetSymbol : null,
            row.ChainId,
            row.UsdAmount,
            row.Rate?.ToString("0.############################", CultureInfo.InvariantCulture),
            row.RateSource,
            row.RequiredConfirmations > 0 ? row.Confirmations : null,
            row.RequiredConfirmations > 0 ? row.RequiredConfirmations : null,
            row.DetailCode,
            row.DetectedAt,
            row.CreditedAt);
}
