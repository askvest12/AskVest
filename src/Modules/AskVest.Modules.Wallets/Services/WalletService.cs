using System.Globalization;
using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Compliance.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Notifications.Contracts;
using AskVest.Modules.Wallets.Configuration;
using AskVest.Modules.Wallets.Custody;
using AskVest.Modules.Wallets.Domain;
using AskVest.Modules.Wallets.Persistence;
using AskVest.Modules.Wallets.Persistence.Entities;
using AskVest.Modules.Wallets.Screening;
using AskVest.Platform;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Wallets.Services;

/// <summary>
/// Deposit instructions and the deposit pipeline. Instructions come from the
/// custody provider and are cached as WalletAddress rows; deposits are
/// discovered by the background job, resolved to a user and token, screened,
/// and credited through the ledger exactly once.
/// </summary>
internal sealed class WalletService(
    WalletsDbContext db,
    CustodyRegistry custody,
    IAddressScreeningProvider screening,
    ICatalog catalog,
    ILedger ledger,
    ApprovedStablecoins approvedStablecoins,
    CryptoDepositCatalog cryptoDeposits,
    IComplianceEligibility eligibility,
    INotifications notifications,
    IOptions<WalletsOptions> options,
    TimeProvider timeProvider,
    ITransactionScope scope,
    IOutbox outbox,
    WalletEventWriter events,
    ILogger<WalletService> logger)
{
    public const string DepositCreditedMessageType = "WalletsDepositCredited";

    public async Task<Result<IReadOnlyList<WalletAddress>>> ListWalletsAsync(
        Guid userId,
        CancellationToken cancellationToken)
    {
        var addresses = await db.WalletAddresses.AsNoTracking()
            .Where(row => row.UserId == userId)
            .OrderBy(row => row.ChainId)
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<WalletAddress>>(addresses);
    }

    public async Task<Result<WalletAddress>> GetWalletAsync(
        Guid userId,
        string chainId,
        CancellationToken cancellationToken)
    {
        var address = await db.WalletAddresses.AsNoTracking()
            .FirstOrDefaultAsync(
                row => row.UserId == userId && row.ChainId == chainId,
                cancellationToken);
        if (address is not null)
        {
            return Result.Success(address);
        }

        return await EnsureInstructionAsync(userId, chainId, cancellationToken);
    }

    public async Task<Result<IReadOnlyList<Deposit>>> ListDepositsAsync(
        Guid userId,
        int limit,
        CancellationToken cancellationToken)
    {
        var deposits = await db.Deposits.AsNoTracking()
            .Where(row => row.UserId == userId)
            .OrderByDescending(row => row.DetectedAt)
            .ThenByDescending(row => row.Id)
            .Take(Math.Clamp(limit, 1, 100))
            .ToListAsync(cancellationToken);
        return Result.Success<IReadOnlyList<Deposit>>(deposits);
    }

    /// <summary>
    /// Returns the deposit instruction for a user and chain, creating the
    /// WalletAddress row on first use. Chains without a custody route fail
    /// closed.
    /// </summary>
    public async Task<Result<WalletAddress>> EnsureInstructionAsync(
        Guid userId,
        string chainId,
        CancellationToken cancellationToken)
    {
        var existing = await db.WalletAddresses
            .FirstOrDefaultAsync(
                row => row.UserId == userId && row.ChainId == chainId,
                cancellationToken);
        if (existing is not null)
        {
            return Result.Success(existing);
        }

        if (!custody.TryResolve(chainId, out var provider))
        {
            return Result.Failure<WalletAddress>(WalletsResults.WalletNotAvailable("no_custody"));
        }

        var instruction = await provider.GetDepositInstructionAsync(
            userId.ToString("D"), chainId, cancellationToken);
        if (instruction.IsFailure)
        {
            return Result.Failure<WalletAddress>(instruction.Error!);
        }

        var address = new WalletAddress
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            ChainId = chainId,
            Address = instruction.Value.Address,
            Memo = instruction.Value.Memo ?? string.Empty,
            ProviderReference = instruction.Value.ProviderReference,
            CreatedAt = timeProvider.GetUtcNow(),
        };
        db.WalletAddresses.Add(address);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success(address);
    }

    /// <summary>
    /// Get-or-create the caller's deposit address for one configured crypto
    /// asset and network pair. The address is per chain, so two assets on
    /// the same chain return the same instruction.
    /// </summary>
    public async Task<Result<CryptoDepositAddress>> GetCryptoDepositAddressAsync(
        Guid userId,
        string assetSymbol,
        string chainId,
        CancellationToken cancellationToken)
    {
        var asset = cryptoDeposits.FindAsset(assetSymbol);
        var network = asset?.Networks.FirstOrDefault(candidate =>
            string.Equals(candidate.ChainId, chainId, StringComparison.Ordinal));
        if (asset is null || network is null)
        {
            return Result.Failure<CryptoDepositAddress>(new Error(
                ErrorCodes.ResourceNotFound,
                "The asset and network pair is not supported for deposits.",
                ErrorType.NotFound));
        }

        if (!network.Enabled)
        {
            return Result.Failure<CryptoDepositAddress>(new Error(
                ErrorCodes.WalletNotAvailable,
                "This network is not currently enabled for deposits.",
                ErrorType.BusinessRule));
        }

        var instruction = await EnsureInstructionAsync(userId, chainId, cancellationToken);
        if (instruction.IsFailure)
        {
            return Result.Failure<CryptoDepositAddress>(instruction.Error!);
        }

        return Result.Success(new CryptoDepositAddress(
            asset.Symbol,
            asset.Name,
            chainId,
            network.DisplayName,
            instruction.Value.Address,
            string.IsNullOrEmpty(instruction.Value.Memo) ? null : instruction.Value.Memo,
            Money(network.MinDeposit),
            network.RequiredConfirmations,
            network.EtaText,
            network.PaymentLinkFormat,
            [.. network.Warnings],
            Money(cryptoDeposits.RateFor(asset) ?? asset.PriceUsd),
            asset.PriceUsd > 0 ? Money(asset.PriceUsd) : null));
    }

    /// <summary>
    /// True when at least one enabled crypto deposit pair exists.
    /// </summary>
    public bool HasEnabledCryptoNetworks()
        => cryptoDeposits.Settings.Assets.Any(asset =>
            asset.Networks.Any(network => network.Enabled));

    /// <summary>
    /// One deposit polling cycle across every routed chain. Each discovered
    /// deposit is stored once by (provider key, provider deposit id) and then
    /// resolved; only final deposits past the dust floor can credit.
    /// </summary>
    public async Task ProcessDepositsAsync(CancellationToken cancellationToken)
    {
        foreach (var (chainId, providerName) in options.Value.Custody.RouteProviders)
        {
            if (!custody.TryResolve(chainId, out var provider))
            {
                continue;
            }

            string? cursor = null;
            do
            {
                var page = await provider.ListDepositsAsync(chainId, cursor, cancellationToken);
                if (page.IsFailure)
                {
                    logger.LogWarning(
                        "Deposit listing failed for chain {ChainId} provider {Provider}.",
                        chainId, providerName);
                    break;
                }

                foreach (var deposit in page.Value.Deposits)
                {
                    await ProcessDepositAsync(provider.ProviderName, deposit, cancellationToken);
                }

                var nextCursor = page.Value.NextCursor;
                if (string.Equals(nextCursor, cursor, StringComparison.Ordinal))
                {
                    // A provider that echoes its cursor would page forever.
                    break;
                }

                cursor = nextCursor;
            }
            while (cursor is not null && !cancellationToken.IsCancellationRequested);
        }
    }

    private async Task ProcessDepositAsync(
        string providerKey,
        CustodyDeposit deposit,
        CancellationToken cancellationToken)
    {
        var existing = await db.Deposits.AsNoTracking()
            .FirstOrDefaultAsync(
                row => row.ProviderKey == providerKey
                    && row.ProviderDepositId == deposit.ProviderDepositId,
                cancellationToken);
        if (existing is not null)
        {
            if (existing.State == DepositState.Pending)
            {
                if (deposit.Finality == CustodyDepositFinality.Final)
                {
                    await ResolveDepositAsync(existing.Id, deposit, cancellationToken);
                }
                else if (deposit.Finality == CustodyDepositFinality.Reversed)
                {
                    await MarkReversedAsync(existing.Id, deposit, cancellationToken);
                }
                else
                {
                    await UpdateProgressAsync(existing.Id, deposit, cancellationToken);
                }
            }
            else if (existing.State == DepositState.Credited
                && deposit.Finality == CustodyDepositFinality.Reversed)
            {
                await FlagReversalAsync(existing.Id, cancellationToken);
            }

            return;
        }

        var destination = await db.WalletAddresses.AsNoTracking()
            .FirstOrDefaultAsync(
                address => address.ChainId == deposit.ChainId
                    && address.Address == deposit.DestinationAddress,
                cancellationToken);

        var cryptoPair = cryptoDeposits.TryResolve(
            deposit.ChainId, deposit.TokenContractAddress, out var pairNetwork, out var pairAsset);
        var row = new Deposit
        {
            Id = Guid.CreateVersion7(),
            ProviderKey = providerKey,
            ProviderDepositId = deposit.ProviderDepositId,
            UserId = destination?.UserId ?? Guid.Empty,
            ChainId = deposit.ChainId,
            TokenId = Guid.Empty,
            Method = "crypto",
            AssetSymbol = pairAsset?.Symbol ?? string.Empty,
            AssetContract = deposit.TokenContractAddress,
            Quantity = deposit.Quantity,
            SenderAddress = deposit.SenderAddress,
            SettlementReference = deposit.SettlementReference,
            State = DepositState.Pending,
            Confirmations = deposit.Confirmations,
            RequiredConfirmations = deposit.RequiredConfirmations > 0
                ? deposit.RequiredConfirmations
                : pairNetwork?.RequiredConfirmations ?? 0,
            DetectedAt = deposit.ObservedAt > timeProvider.GetUtcNow()
                ? timeProvider.GetUtcNow()
                : deposit.ObservedAt,
        };
        db.Deposits.Add(row);
        await db.SaveChangesAsync(cancellationToken);

        if (destination is not null && deposit.Finality == CustodyDepositFinality.Pending)
        {
            await NotifyAsync(
                destination.UserId,
                "crypto_deposit_detected",
                "Deposit detected",
                $"We detected {Money(deposit.Quantity)} {row.AssetSymbol} on {row.ChainId}. It will be credited once it confirms.",
                row.Id,
                cancellationToken);
        }

        if (deposit.Finality == CustodyDepositFinality.Final)
        {
            await ResolveDepositAsync(row.Id, deposit, cancellationToken);
        }
        else if (deposit.Finality == CustodyDepositFinality.Reversed)
        {
            await MarkReversedAsync(row.Id, deposit, cancellationToken);
        }
    }

    /// <summary>
    /// Refreshes confirmation progress on a still-pending deposit so the
    /// activity feed can show detected versus confirming.
    /// </summary>
    private async Task UpdateProgressAsync(
        Guid depositId,
        CustodyDeposit deposit,
        CancellationToken cancellationToken)
    {
        var row = await db.Deposits.FirstOrDefaultAsync(d => d.Id == depositId, cancellationToken);
        if (row is null || row.State != DepositState.Pending)
        {
            return;
        }

        row.Confirmations = deposit.Confirmations;
        if (deposit.RequiredConfirmations > 0)
        {
            row.RequiredConfirmations = deposit.RequiredConfirmations;
        }

        await db.SaveChangesAsync(cancellationToken);
    }

    private async Task MarkReversedAsync(
        Guid depositId,
        CustodyDeposit deposit,
        CancellationToken cancellationToken)
    {
        var row = await db.Deposits.FirstOrDefaultAsync(d => d.Id == depositId, cancellationToken);
        if (row is null || row.State != DepositState.Pending)
        {
            return;
        }

        row.State = DepositState.Ignored;
        row.DetailCode = "reversed";
        await db.SaveChangesAsync(cancellationToken);
        if (row.UserId != Guid.Empty)
        {
            await NotifyAsync(
                row.UserId,
                "crypto_deposit_rejected",
                "Deposit rejected",
                "A detected deposit was reversed on the network and will not be credited.",
                row.Id,
                cancellationToken);
        }
    }

    /// <summary>
    /// A credited deposit that the provider later reports as reversed is
    /// quarantined for operator review; the ledger is never silently
    /// unwound.
    /// </summary>
    private async Task FlagReversalAsync(Guid depositId, CancellationToken cancellationToken)
    {
        var row = await db.Deposits.FirstOrDefaultAsync(d => d.Id == depositId, cancellationToken);
        if (row is null || row.State != DepositState.Credited)
        {
            return;
        }

        row.State = DepositState.Quarantined;
        row.DetailCode = "reorg_after_credit";
        await db.SaveChangesAsync(cancellationToken);
        await NotifyAsync(
            row.UserId,
            "crypto_deposit_held",
            "Deposit under review",
            "A credited deposit needs operator review after a network reversal.",
            row.Id,
            cancellationToken);
    }

    /// <summary>
    /// Operator release path for held crypto deposits. Credit re-runs the
    /// conversion with the current rate; reject marks the deposit ignored
    /// without touching the ledger. Non-crypto held deposits are refused
    /// because their credit path is token-denominated.
    /// </summary>
    public async Task<Result> ResolveHeldDepositAsync(
        Guid depositId,
        bool credit,
        CancellationToken cancellationToken)
    {
        var ownsScope = !scope.IsActive;
        if (ownsScope)
        {
            await scope.BeginAsync(cancellationToken);
        }

        try
        {
            await EnlistAsync(cancellationToken);
            var row = await db.Deposits.FirstOrDefaultAsync(d => d.Id == depositId, cancellationToken);
            if (row is null || row.State != DepositState.Quarantined)
            {
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                return Result.Failure(new Error(
                    ErrorCodes.ResourceNotFound,
                    "The deposit is not held.",
                    ErrorType.NotFound));
            }

            if (!credit)
            {
                row.State = DepositState.Ignored;
                row.DetailCode = "operator_rejected";
                await db.SaveChangesAsync(cancellationToken);
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                await NotifyAsync(
                    row.UserId,
                    "crypto_deposit_rejected",
                    "Deposit rejected",
                    "A held crypto deposit was reviewed and will not be credited.",
                    row.Id,
                    cancellationToken);
                return Result.Success();
            }

            if (!cryptoDeposits.TryResolve(
                    row.ChainId, row.AssetContract, out var network, out var asset)
                || network is null || asset is null)
            {
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                return Result.Failure(new Error(
                    ErrorCodes.ValidationFailed,
                    "Only configured crypto deposits can be released here.",
                    ErrorType.BusinessRule));
            }

            var deposit = new CustodyDeposit(
                row.ProviderKey,
                row.ProviderDepositId,
                string.Empty,
                row.ChainId,
                row.AssetContract,
                row.Quantity,
                row.SenderAddress,
                row.SettlementReference,
                CustodyDepositFinality.Final,
                row.DetectedAt);
            // ResolveCryptoDepositAsync owns the commit on every exit path.
            await ResolveCryptoDepositAsync(row, row.UserId, network, asset, deposit, ownsScope, cancellationToken);
            var refreshed = await db.Deposits.AsNoTracking()
                .FirstAsync(d => d.Id == depositId, cancellationToken);
            return refreshed.State == DepositState.Credited
                ? Result.Success()
                : Result.Failure(new Error(
                    ErrorCodes.ValidationFailed,
                    $"The deposit stayed held ({refreshed.DetailCode}).",
                    ErrorType.BusinessRule));
        }
        catch
        {
            await RollbackAsync(ownsScope, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Resolves destination, token and screening for a pending deposit and
    /// either credits it, quarantines it, ignores it, or leaves it pending.
    /// Runs inside its own transaction scope.
    /// </summary>
    private async Task ResolveDepositAsync(
        Guid depositId,
        CustodyDeposit deposit,
        CancellationToken cancellationToken)
    {
        var ownsScope = !scope.IsActive;
        if (ownsScope)
        {
            await scope.BeginAsync(cancellationToken);
        }

        try
        {
            await EnlistAsync(cancellationToken);
            var row = await db.Deposits
                .FirstOrDefaultAsync(d => d.Id == depositId, cancellationToken);
            if (row is null || row.State != DepositState.Pending)
            {
                await CommitIfOwnerAsync(ownsScope, cancellationToken);
                return;
            }

            var destination = await db.WalletAddresses.AsNoTracking()
                .FirstOrDefaultAsync(
                    address => address.ChainId == deposit.ChainId
                        && address.Address == deposit.DestinationAddress,
                    cancellationToken);
            if (destination is null)
            {
                await IgnoreAsync(row, "destination_unknown", ownsScope, cancellationToken);
                return;
            }

            // Configured crypto deposit pairs convert to USD cash. Pairs that
            // resolve here never fall through to the token or stablecoin
            // paths, so a USDT deposit on a supported network always lands as
            // a cash balance.
            if (cryptoDeposits.TryResolve(
                    deposit.ChainId, deposit.TokenContractAddress, out var pairNetwork, out var pairAsset)
                && pairNetwork is not null && pairAsset is not null)
            {
                await ResolveCryptoDepositAsync(
                    row, destination.UserId, pairNetwork, pairAsset, deposit, ownsScope, cancellationToken);
                return;
            }

            // Approved stablecoins credit a cash asset; every other contract
            // must resolve to a listed catalog token. Both paths share the
            // same dust, screening, finality and exactly-once rules.
            string assetCode;
            int assetDecimals;
            AssetKind assetKind;
            decimal dust;
            CatalogToken? token = null;
            if (approvedStablecoins.TryResolve(
                    deposit.ChainId, deposit.TokenContractAddress, out var stablecoin)
                && stablecoin is not null)
            {
                assetCode = stablecoin.LedgerAssetCode;
                assetDecimals = stablecoin.Decimals;
                assetKind = AssetKind.Stablecoin;
                dust = stablecoin.DustMinimum ?? options.Value.DefaultDustMinimum;
            }
            else
            {
                var tokens = await catalog.ListListedTokensForChainAsync(deposit.ChainId, cancellationToken);
                token = tokens.FirstOrDefault(candidate =>
                    string.Equals(candidate.CanonicalAddress, deposit.TokenContractAddress, StringComparison.Ordinal));
                if (token is null)
                {
                    await IgnoreAsync(row, "token_unknown", ownsScope, cancellationToken);
                    return;
                }

                assetCode = token.LedgerAssetCode;
                assetDecimals = token.Decimals;
                assetKind = AssetKind.Token;
                dust = DustMinimumFor(token.Id);
            }

            if (deposit.Quantity < dust)
            {
                await IgnoreAsync(row, "dust", ownsScope, cancellationToken);
                return;
            }

            if (await ScreenDepositAsync(row, destination.UserId, deposit, ownsScope, cancellationToken))
            {
                return;
            }

            await CreditAsync(row, destination.UserId, token, assetCode, assetDecimals, assetKind, ownsScope, cancellationToken);
        }
        catch
        {
            await RollbackAsync(ownsScope, cancellationToken);
            throw;
        }
    }

    /// <summary>
    /// Sender screening shared by every deposit path. Returns true when the
    /// deposit was quarantined or left pending for retry; false when the
    /// caller may continue to credit.
    /// </summary>
    private async Task<bool> ScreenDepositAsync(
        Deposit row,
        Guid userId,
        CustodyDeposit deposit,
        bool ownsScope,
        CancellationToken cancellationToken)
    {
        var verdict = await screening.ScreenAsync(
            deposit.ChainId, deposit.SenderAddress, cancellationToken);
        if (verdict.Kind == ScreeningOutcomeKind.Hit)
        {
            row.State = DepositState.Quarantined;
            row.DetailCode = "screening_hit";
            row.UserId = userId;
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);
            await NotifyHeldAsync(row, cancellationToken);
            if (logger.IsEnabled(LogLevel.Information))
            {
                logger.LogInformation("Deposit {DepositId} quarantined.", row.Id);
            }

            return true;
        }

        if (verdict.Kind == ScreeningOutcomeKind.Error)
        {
            // Fail closed: the deposit stays pending and is retried on the
            // next cycle; it is never credited on uncertainty.
            await CommitIfOwnerAsync(ownsScope, cancellationToken);
            return true;
        }

        return false;
    }

    /// <summary>
    /// Resolves a configured crypto deposit pair: the asset converts to the
    /// cash asset at the current rate. Disabled networks, sub-minimum
    /// amounts, unverified users and unpriced or off-peg rates all hold the
    /// deposit for operator review instead of guessing.
    /// </summary>
    private async Task ResolveCryptoDepositAsync(
        Deposit row,
        Guid userId,
        CryptoDepositNetworkOption network,
        CryptoDepositAssetOption asset,
        CustodyDeposit deposit,
        bool ownsScope,
        CancellationToken cancellationToken)
    {
        row.UserId = userId;
        row.AssetSymbol = asset.Symbol;
        row.AssetContract = deposit.TokenContractAddress;

        if (!network.Enabled)
        {
            await HoldAsync(row, "network_disabled", ownsScope, cancellationToken);
            return;
        }

        if (deposit.Quantity < network.MinDeposit)
        {
            await HoldAsync(row, "below_minimum", ownsScope, cancellationToken);
            return;
        }

        if (await ScreenDepositAsync(row, userId, deposit, ownsScope, cancellationToken))
        {
            return;
        }

        var access = await eligibility.GetEligibilityAsync(userId, cancellationToken);
        if (!access.RealAllowed)
        {
            // Funds arrived before the account was fully eligible; the deposit
            // waits for an operator rather than crediting an unverified user.
            await HoldAsync(row, "verification_required", ownsScope, cancellationToken);
            return;
        }

        var (usdAmount, rate, rateSource, holdReason) = cryptoDeposits.Convert(asset, deposit.Quantity);
        if (holdReason is not null || usdAmount is null)
        {
            row.Rate = rate;
            row.RateSource = rateSource;
            await HoldAsync(row, holdReason!, ownsScope, cancellationToken);
            return;
        }

        var cashCode = cryptoDeposits.Settings.CashAssetCode;
        // The cash asset may already be seeded (USD at scale 6) or registered
        // by another flow; adopt its existing scale instead of failing on a
        // mismatch.
        var existingAsset = await ledger.GetAssetInfoAsync(cashCode, cancellationToken);
        var scale = existingAsset?.Scale ?? cryptoDeposits.Settings.CashAssetScale;
        var registered = await ledger.RegisterAssetAsync(
            cashCode, AssetKind.Fiat, scale, cancellationToken);
        if (registered.IsFailure)
        {
            row.DetailCode = "asset_registration_failed";
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);
            return;
        }

        var journal = await ledger.PostJournalAsync(new PostJournalRequest(
            $"wallets:deposit:{row.Id:N}:credit",
            Book.Real,
            LedgerReasonCodes.Deposit,
            "crypto_deposit",
            row.Id,
            [
                new LedgerLine(LedgerAccounts.SystemClearing(Book.Real), cashCode, -usdAmount.Value),
                new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, userId), cashCode, usdAmount.Value),
            ]), cancellationToken);
        if (journal.IsFailure)
        {
            await RollbackAsync(ownsScope, cancellationToken);
            logger.LogWarning("Deposit {DepositId} credit failed with {ErrorCode}.", row.Id, journal.Error!.Code);
            return;
        }

        var now = timeProvider.GetUtcNow();
        row.State = DepositState.Credited;
        row.AssetCode = cashCode;
        row.UsdAmount = usdAmount.Value;
        row.Rate = rate;
        row.RateSource = rateSource;
        row.CreditJournalId = journal.Value.Id;
        row.CreditedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        events.Write(
            userId, WalletEventType.DepositCredited, "deposit", row.Id,
            null, WalletsText.ToDb(DepositState.Credited), null);
        await outbox.EnqueueAsync(
            DepositCreditedMessageType,
            new { depositId = row.Id },
            $"wallets:deposit:{row.Id:N}",
            cancellationToken);
        await CommitIfOwnerAsync(ownsScope, cancellationToken);
        await NotifyAsync(
            userId,
            "crypto_deposit_credited",
            "Deposit credited",
            $"Your {Money(usdAmount.Value)} deposit was credited to your cash balance.",
            row.Id,
            cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Crypto deposit {DepositId} credited.", row.Id);
        }
    }

    private async Task HoldAsync(
        Deposit row,
        string detailCode,
        bool ownsScope,
        CancellationToken cancellationToken)
    {
        row.State = DepositState.Quarantined;
        row.DetailCode = detailCode;
        await db.SaveChangesAsync(cancellationToken);
        await CommitIfOwnerAsync(ownsScope, cancellationToken);
        await NotifyHeldAsync(row, cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Deposit {DepositId} held with {DetailCode}.", row.Id, detailCode);
        }
    }

    private async Task NotifyHeldAsync(Deposit row, CancellationToken cancellationToken)
    {
        if (row.UserId == Guid.Empty)
        {
            return;
        }

        await NotifyAsync(
            row.UserId,
            "crypto_deposit_held",
            "Deposit under review",
            "A crypto deposit needs review before it can be credited.",
            row.Id,
            cancellationToken);
    }

    private async Task NotifyAsync(
        Guid userId,
        string type,
        string title,
        string body,
        Guid depositId,
        CancellationToken cancellationToken)
    {
        var notice = await notifications.NotifyAsync(new NotificationRequest(
            userId,
            type,
            NotificationCategories.Funding,
            NotificationBooks.Real,
            title,
            body,
            "WalletDeposit",
            depositId.ToString("N"),
            $"wallets:deposit:{depositId:N}:{type}"), cancellationToken);
        if (notice.IsFailure)
        {
            logger.LogWarning("Deposit notification failed for {DepositId}.", depositId);
        }
    }

    private static string Money(decimal value)
        => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private async Task CreditAsync(
        Deposit row,
        Guid userId,
        CatalogToken? token,
        string assetCode,
        int assetDecimals,
        AssetKind assetKind,
        bool ownsScope,
        CancellationToken cancellationToken)
    {
        var registered = await ledger.RegisterAssetAsync(
            assetCode, assetKind, assetDecimals, cancellationToken);
        if (registered.IsFailure)
        {
            row.DetailCode = "asset_registration_failed";
            await db.SaveChangesAsync(cancellationToken);
            await CommitIfOwnerAsync(ownsScope, cancellationToken);
            return;
        }

        var journal = await ledger.PostJournalAsync(new PostJournalRequest(
            $"wallets:deposit:{row.Id:N}:credit",
            Book.Real,
            LedgerReasonCodes.Deposit,
            "wallet_deposit",
            row.Id,
            [
                new LedgerLine(LedgerAccounts.SystemClearing(Book.Real), assetCode, -row.Quantity),
                new LedgerLine(LedgerAccounts.UserAvailable(Book.Real, userId), assetCode, row.Quantity),
            ]), cancellationToken);
        if (journal.IsFailure)
        {
            await RollbackAsync(ownsScope, cancellationToken);
            logger.LogWarning("Deposit {DepositId} credit failed with {ErrorCode}.", row.Id, journal.Error!.Code);
            return;
        }

        var now = timeProvider.GetUtcNow();
        row.UserId = userId;
        row.TokenId = token?.Id ?? Guid.Empty;
        row.AssetCode = assetCode;
        row.State = DepositState.Credited;
        row.CreditJournalId = journal.Value.Id;
        row.CreditedAt = now;
        await db.SaveChangesAsync(cancellationToken);
        events.Write(
            userId, WalletEventType.DepositCredited, "deposit", row.Id,
            null, WalletsText.ToDb(DepositState.Credited), null);
        await outbox.EnqueueAsync(
            DepositCreditedMessageType,
            new { depositId = row.Id },
            $"wallets:deposit:{row.Id:N}",
            cancellationToken);
        await CommitIfOwnerAsync(ownsScope, cancellationToken);
        if (logger.IsEnabled(LogLevel.Information))
        {
            logger.LogInformation("Deposit {DepositId} credited.", row.Id);
        }
    }

    private async Task IgnoreAsync(
        Deposit row,
        string detailCode,
        bool ownsScope,
        CancellationToken cancellationToken)
    {
        row.State = DepositState.Ignored;
        row.DetailCode = detailCode;
        await db.SaveChangesAsync(cancellationToken);
        await CommitIfOwnerAsync(ownsScope, cancellationToken);
    }

    private decimal DustMinimumFor(Guid tokenId)
    {
        var settings = options.Value;
        if (settings.DustMinimums.TryGetValue(tokenId.ToString("D"), out var perToken))
        {
            return perToken;
        }

        return settings.DefaultDustMinimum;
    }

    private async Task EnlistAsync(CancellationToken cancellationToken)
    {
        if (scope.Transaction is not null)
        {
            await db.Database.UseTransactionAsync(scope.Transaction, cancellationToken);
        }
    }

    private async Task CommitIfOwnerAsync(bool ownsScope, CancellationToken cancellationToken)
    {
        if (ownsScope)
        {
            await scope.CommitAsync(cancellationToken);
        }
    }

    private async Task RollbackAsync(bool ownsScope, CancellationToken cancellationToken)
    {
        if (ownsScope && scope.IsActive)
        {
            await scope.RollbackAsync(cancellationToken);
        }
    }
}
