using AskVest.SharedKernel;

namespace AskVest.Modules.Wallets.Contracts;

/// <summary>
/// Operator surface for held crypto deposits. There is no HTTP route for
/// this contract yet; it exists so the release path is implemented and
/// testable before an operator surface is chosen.
/// </summary>
public interface IWalletsOperator
{
    /// <summary>
    /// One page of deposits waiting for review, oldest first so the longest
    /// waits surface early.
    /// </summary>
    Task<IReadOnlyList<WalletsDepositHold>> ListHeldAsync(
        int limit,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Credits a held deposit using its stored conversion terms. Fails when
    /// the deposit is not held or its stored rate can no longer be applied.
    /// </summary>
    Task<Result> ReleaseDepositAsync(Guid depositId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Marks a held deposit rejected without crediting; the funds stay with
    /// the provider and an operator handles the return off-platform.
    /// </summary>
    Task<Result> RejectDepositAsync(Guid depositId, CancellationToken cancellationToken = default);
}

/// <summary>One held deposit row for the operator contract.</summary>
public sealed record WalletsDepositHold(
    Guid Id,
    Guid UserId,
    string AssetSymbol,
    string ChainId,
    decimal Quantity,
    decimal? UsdAmount,
    string? Rate,
    string? DetailCode,
    DateTimeOffset DetectedAt);
