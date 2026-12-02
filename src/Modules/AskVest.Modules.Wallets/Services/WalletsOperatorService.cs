using AskVest.Modules.Wallets.Contracts;
using AskVest.Modules.Wallets.Domain;
using AskVest.Modules.Wallets.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Wallets.Services;

/// <summary>
/// Operator surface for held crypto deposits. There is no HTTP route yet;
/// the contract exists so the release path is implemented and testable.
/// </summary>
internal sealed class WalletsOperatorService(
    WalletsDbContext db,
    WalletService wallets)
    : IWalletsOperator
{
    public async Task<IReadOnlyList<WalletsDepositHold>> ListHeldAsync(
        int limit,
        CancellationToken cancellationToken = default)
    {
        var rows = await db.Deposits.AsNoTracking()
            .Where(row => row.State == DepositState.Quarantined)
            .OrderBy(row => row.DetectedAt)
            .Take(Math.Clamp(limit, 1, 200))
            .Select(row => new WalletsDepositHold(
                row.Id,
                row.UserId,
                row.AssetSymbol,
                row.ChainId,
                row.Quantity,
                row.UsdAmount,
                row.Rate == null ? null : row.Rate.Value.ToString("0.############################"),
                row.DetailCode,
                row.DetectedAt))
            .ToListAsync(cancellationToken);
        return rows;
    }

    public Task<Result> ReleaseDepositAsync(Guid depositId, CancellationToken cancellationToken = default)
        => wallets.ResolveHeldDepositAsync(depositId, credit: true, cancellationToken);

    public Task<Result> RejectDepositAsync(Guid depositId, CancellationToken cancellationToken = default)
        => wallets.ResolveHeldDepositAsync(depositId, credit: false, cancellationToken);
}
