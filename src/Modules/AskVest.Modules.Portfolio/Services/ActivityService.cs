using System.Globalization;
using System.Text.Json;
using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Funding.Contracts;
using AskVest.Modules.Gifts.Contracts;
using AskVest.Modules.Ledger.Contracts;
using AskVest.Modules.Portfolio.Configuration;
using AskVest.Modules.Portfolio.Contracts;
using AskVest.Modules.Practice.Contracts;
using AskVest.Modules.Wallets.Contracts;
using AskVest.SharedKernel;
using Microsoft.Extensions.Options;

namespace AskVest.Modules.Portfolio.Services;

/// <summary>
/// The unified activity feed. It merges three keyset-paged sources (ledger
/// journals, practice orders, funding events) newest-first. The cursor
/// stores one (at, id) position per source so filtered-out or
/// not-yet-consumed rows can never be skipped. Positions use the row's
/// own timestamp and id, so the merge stays correct even when sources
/// interleave.
/// </summary>
internal sealed class ActivityService(
    ILedger ledger,
    IPractice practice,
    IFundingActivity funding,
    IGiftsActivity gifts,
    IWalletsActivity wallets,
    ICatalog catalog,
    IOptions<PortfolioOptions> options)
{
    private const int DefaultLimit = 20;
    private const int MaxLimit = 50;

    private static readonly HashSet<string> AllowedTypes = new(StringComparer.Ordinal)
    {
        "deposit", "withdrawal", "conversion", "trade", "practice_credit",
        "practice_reset", "dividend", "fee", "adjustment", "corporate_action", "gift", "other",
    };

    private static readonly IReadOnlyDictionary<string, string> ReasonTypes =
        new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [LedgerReasonCodes.PracticeCreditGrant] = "practice_credit",
            [LedgerReasonCodes.PracticeReset] = "practice_reset",
            [LedgerReasonCodes.Deposit] = "deposit",
            [LedgerReasonCodes.Withdrawal] = "withdrawal",
            [LedgerReasonCodes.Conversion] = "conversion",
            [LedgerReasonCodes.Dividend] = "dividend",
            [LedgerReasonCodes.Fee] = "fee",
            [LedgerReasonCodes.Adjustment] = "adjustment",
            [LedgerReasonCodes.CorporateActionSplit] = "corporate_action",
        };

    private static readonly HashSet<string> AllReasonCodes = new(StringComparer.Ordinal)
    {
        LedgerReasonCodes.PracticeCreditGrant,
        LedgerReasonCodes.PracticeReset,
        LedgerReasonCodes.Deposit,
        LedgerReasonCodes.Withdrawal,
        LedgerReasonCodes.Hold,
        LedgerReasonCodes.Release,
        LedgerReasonCodes.TradeBuy,
        LedgerReasonCodes.TradeSell,
        LedgerReasonCodes.CorporateActionSplit,
        LedgerReasonCodes.Dividend,
        LedgerReasonCodes.Fee,
        LedgerReasonCodes.Reversal,
        LedgerReasonCodes.Adjustment,
        LedgerReasonCodes.Conversion,
        LedgerReasonCodes.DepositReversal,
    };

    private static readonly HashSet<string> AlwaysExcluded = new(StringComparer.Ordinal)
    {
        LedgerReasonCodes.TradeBuy,
        LedgerReasonCodes.TradeSell,
        LedgerReasonCodes.Hold,
        LedgerReasonCodes.Release,
        LedgerReasonCodes.Reversal,
        LedgerReasonCodes.GiftHold,
        LedgerReasonCodes.GiftClaim,
        LedgerReasonCodes.GiftRelease,
    };

    private static readonly HashSet<string> RealOnlyExcluded = new(StringComparer.Ordinal)
    {
        LedgerReasonCodes.Deposit,
        LedgerReasonCodes.Withdrawal,
        LedgerReasonCodes.DepositReversal,
        LedgerReasonCodes.Conversion,
    };

    private static readonly HashSet<string> NoReasons = new(StringComparer.Ordinal);

    private enum SourceKind
    {
        Journal,
        Order,
        Funding,
        Gift,
        Wallet,
    }

    private sealed record Position(DateTimeOffset At, Guid Id);

    private sealed record Candidate(
        SourceKind Source,
        int Rank,
        ActivityItem Item,
        Position Position);

    public async Task<Result<ActivityPage>> GetActivityAsync(
        Guid userId,
        Book book,
        string? type,
        int? limit,
        string? cursor,
        CancellationToken cancellationToken)
    {
        var typeFilter = string.IsNullOrWhiteSpace(type) ? null : type.Trim().ToLowerInvariant();
        if (typeFilter is not null && !AllowedTypes.Contains(typeFilter))
        {
            return Result.Failure<ActivityPage>(new Error(
                ErrorCodes.ValidationFailed,
                "The activity type filter is not supported.",
                ErrorType.Validation));
        }

        var positions = DecodeCursor(cursor);
        if (positions is null)
        {
            return Result.Failure<ActivityPage>(new Error(
                ErrorCodes.ValidationFailed,
                "The cursor is invalid.",
                ErrorType.Validation));
        }

        var pageSize = Math.Clamp(limit ?? DefaultLimit, 1, MaxLimit);
        var fetchLimit = pageSize + 1;
        var cashAssets = options.Value.CashEquivalentAssets
            .Select(asset => asset.ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);

        var candidates = new List<Candidate>();

        var journalReasons = JournalReasons(book, typeFilter);
        if (journalReasons.include is not null || journalReasons.exclude is not null)
        {
            var journalPosition = positions.GetValueOrDefault(SourceKind.Journal);
            var rows = await ledger.GetActivityJournalsAsync(
                userId,
                book,
                journalReasons.include,
                journalReasons.exclude ?? NoReasons,
                cashAssets,
                journalPosition?.At,
                journalPosition?.Id,
                fetchLimit,
                cancellationToken);
            foreach (var row in rows)
            {
                candidates.Add(new Candidate(
                    SourceKind.Journal,
                    0,
                    JournalItem(row),
                    new Position(row.PostedAt, row.JournalId)));
            }
        }

        if (book == Book.Practice && (typeFilter is null || typeFilter == "trade"))
        {
            var orderPosition = positions.GetValueOrDefault(SourceKind.Order);
            var orders = await practice.GetOrderActivityPageAsync(
                userId,
                orderPosition?.At,
                orderPosition?.Id,
                fetchLimit,
                cancellationToken);
            foreach (var order in orders)
            {
                candidates.Add(new Candidate(
                    SourceKind.Order,
                    1,
                    OrderItem(order),
                    new Position(order.ActivityAt, order.OrderId)));
            }
        }

        var fundingKinds = FundingKinds(typeFilter);
        if (book == Book.Real && fundingKinds is not { Count: 0 })
        {
            var fundingPosition = positions.GetValueOrDefault(SourceKind.Funding);
            var fundingRows = await funding.ListActivityAsync(
                userId,
                fundingPosition?.At,
                fundingPosition?.Id,
                fundingKinds,
                fetchLimit,
                cancellationToken);
            foreach (var item in fundingRows)
            {
                candidates.Add(new Candidate(
                    SourceKind.Funding,
                    2,
                    FundingItem(item),
                    new Position(item.At, item.Id)));
            }
        }

        if (book == Book.Real && (typeFilter is null || typeFilter == "deposit"))
        {
            var walletPosition = positions.GetValueOrDefault(SourceKind.Wallet);
            var walletRows = await wallets.ListActivityAsync(
                userId,
                walletPosition?.At,
                walletPosition?.Id,
                fetchLimit,
                cancellationToken);
            foreach (var item in walletRows)
            {
                candidates.Add(new Candidate(
                    SourceKind.Wallet,
                    4,
                    WalletItem(item),
                    new Position(item.At, item.Id)));
            }
        }

        if (book == Book.Real && (typeFilter is null || typeFilter == "gift"))
        {
            var giftPosition = positions.GetValueOrDefault(SourceKind.Gift);
            var giftRows = await gifts.ListActivityAsync(
                userId,
                giftPosition?.At,
                giftPosition?.Id,
                fetchLimit,
                cancellationToken);
            foreach (var item in giftRows)
            {
                candidates.Add(new Candidate(
                    SourceKind.Gift,
                    3,
                    GiftItem(item),
                    new Position(item.At, item.Id)));
            }
        }

        var ordered = candidates
            .OrderByDescending(candidate => candidate.Position.At)
            .ThenBy(candidate => candidate.Rank)
            .ThenByDescending(candidate => candidate.Position.Id)
            .ToList();

        var page = ordered.Take(pageSize).ToList();
        var perSource = page
            .GroupBy(candidate => candidate.Source)
            .ToDictionary(group => group.Key, group => group.Count());

        var instrumentIds = page
            .Select(candidate => candidate.Item.InstrumentId)
            .Where(id => id is not null)
            .Select(id => id!)
            .Distinct(StringComparer.Ordinal)
            .ToList();
        var symbols = instrumentIds.Count == 0
            ? new Dictionary<string, string>(StringComparer.Ordinal)
            : (await catalog.ListInstrumentsAsync(instrumentIds, cancellationToken))
                .ToDictionary(instrument => instrument.Id, instrument => instrument.Symbol, StringComparer.Ordinal);

        var items = page
            .Select(candidate => WithSymbol(candidate.Item, symbols))
            .ToList();

        var nextPositions = new Dictionary<SourceKind, Position>(positions);
        var sourceLists = new Dictionary<SourceKind, List<Candidate>>
        {
            [SourceKind.Journal] = ordered.Where(c => c.Source == SourceKind.Journal).ToList(),
            [SourceKind.Order] = ordered.Where(c => c.Source == SourceKind.Order).ToList(),
            [SourceKind.Funding] = ordered.Where(c => c.Source == SourceKind.Funding).ToList(),
            [SourceKind.Gift] = ordered.Where(c => c.Source == SourceKind.Gift).ToList(),
            [SourceKind.Wallet] = ordered.Where(c => c.Source == SourceKind.Wallet).ToList(),
        };
        foreach (var (source, count) in perSource)
        {
            var consumedItems = sourceLists[source].Take(count).ToList();
            if (consumedItems.Count > 0)
            {
                nextPositions[source] = consumedItems[^1].Position;
            }
        }

        var hasMore = ordered.Count > pageSize;
        return Result.Success(new ActivityPage(
            items,
            hasMore ? EncodeCursor(nextPositions) : null,
            hasMore));
    }

    public async Task<Result<ActivityDetail>> GetActivityItemAsync(
        Guid userId,
        Book book,
        string feedId,
        CancellationToken cancellationToken)
    {
        var separator = feedId.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator == feedId.Length - 1
            || !Guid.TryParse(feedId[(separator + 1)..], out var id))
        {
            return Result.Failure<ActivityDetail>(new Error(
                ErrorCodes.ResourceNotFound,
                "The activity item was not found.",
                ErrorType.NotFound));
        }

        var kind = feedId[..separator];
        var item = kind switch
        {
            "journal" => await JournalDetail(userId, book, id, cancellationToken),
            "order" when book == Book.Practice => await OrderDetail(userId, id, cancellationToken),
            "deposit" or "deposit_intent" or "withdrawal" or "conversion" when book == Book.Real
                => await FundingDetail(userId, kind, id, cancellationToken),
            "gift" when book == Book.Real => await GiftDetail(userId, id, cancellationToken),
            "crypto_deposit" when book == Book.Real => await WalletDetail(userId, id, cancellationToken),
            _ => null,
        };

        if (item is null)
        {
            return Result.Failure<ActivityDetail>(new Error(
                ErrorCodes.ResourceNotFound,
                "The activity item was not found.",
                ErrorType.NotFound));
        }

        return Result.Success(item);
    }

    private async Task<ActivityDetail?> JournalDetail(
        Guid userId, Book book, Guid journalId, CancellationToken cancellationToken)
    {
        var movements = await ledger.GetJournalMovementsAsync(userId, book, journalId, cancellationToken);
        if (movements is null || movements.Count == 0)
        {
            return null;
        }

        var first = movements[0];
        var cashAssets = options.Value.CashEquivalentAssets
            .Select(asset => asset.ToUpperInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var cashRows = movements.Where(m => cashAssets.Contains(m.AssetCode)).ToList();
        var amount = cashRows.Count > 0 ? cashRows.Sum(m => m.Amount) : (decimal?)null;
        var currency = cashRows.Select(m => m.AssetCode).Distinct(StringComparer.Ordinal).ToList() is { Count: 1 } codes
            ? codes[0]
            : cashRows.Count > 0 ? "USD" : null;
        var item = new ActivityItem(
            $"journal:{journalId}",
            TypeForReason(first.ReasonCode),
            "completed",
            first.PostedAt,
            TitleFor(TypeForReason(first.ReasonCode), null),
            amount,
            currency,
            null,
            null,
            null,
            journalId.ToString());

        var related = JsonSerializer.SerializeToElement(new
        {
            reasonCode = first.ReasonCode,
            postedAt = first.PostedAt,
            movements = movements.Select(m => new
            {
                assetCode = m.AssetCode,
                amount = m.Amount.ToString("0.############################", CultureInfo.InvariantCulture),
            }),
        });
        return new ActivityDetail(item, related);
    }

    private async Task<ActivityDetail?> OrderDetail(
        Guid userId, Guid orderId, CancellationToken cancellationToken)
    {
        var order = await practice.GetOrderActivityAsync(userId, orderId, cancellationToken);
        if (order is null)
        {
            return null;
        }

        var symbols = await SymbolsFor([order.InstrumentId], cancellationToken);
        var item = WithSymbol(OrderItem(order), symbols);
        var related = JsonSerializer.SerializeToElement(new
        {
            state = order.State,
            type = order.Type,
            side = order.Side,
            requestedAmount = Money(order.RequestedAmount),
            requestedQuantity = Money(order.RequestedQuantity),
            sellAll = order.SellAll,
            stopPrice = Money(order.StopPrice),
            filledQuantity = Money(order.FilledQuantity),
            fillPrice = Money(order.FillPrice),
            cashAmount = Money(order.CashAmount),
            fee = Money(order.Fee),
            createdAt = order.CreatedAt,
            filledAt = order.FilledAt,
            cancelledAt = order.CancelledAt,
        });
        return new ActivityDetail(item, related);
    }

    private async Task<ActivityDetail?> FundingDetail(
        Guid userId, string kind, Guid id, CancellationToken cancellationToken)
    {
        var detail = await funding.GetActivityDetailAsync(userId, kind, id, cancellationToken);
        if (detail is null)
        {
            return null;
        }

        var type = kind == "deposit_intent" ? "deposit" : kind;
        var item = new ActivityItem(
            $"{kind}:{id}",
            type,
            detail.Status,
            detail.At,
            TitleFor(type, null),
            detail.Amount,
            detail.Currency,
            null,
            null,
            null,
            id.ToString());

        var related = JsonSerializer.SerializeToElement(new
        {
            kind = detail.Kind,
            status = detail.Status,
            amount = Money(detail.Amount),
            currency = detail.Currency,
            secondaryAmount = Money(detail.SecondaryAmount),
            secondaryCurrency = detail.SecondaryCurrency,
            feeAmount = Money(detail.FeeAmount),
            detailCode = detail.DetailCode,
            createdAt = detail.CreatedAt,
            updatedAt = detail.UpdatedAt,
        });
        return new ActivityDetail(item, related);
    }

    private async Task<IReadOnlyDictionary<string, string>> SymbolsFor(
        IReadOnlyCollection<string> instrumentIds,
        CancellationToken cancellationToken)
    {
        if (instrumentIds.Count == 0)
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var instruments = await catalog.ListInstrumentsAsync(instrumentIds, cancellationToken);
        return instruments.ToDictionary(
            instrument => instrument.Id,
            instrument => instrument.Symbol,
            StringComparer.Ordinal);
    }

    private static string? Money(decimal? value)
        => value?.ToString("0.############################", CultureInfo.InvariantCulture);

    private static ActivityItem WithSymbol(
        ActivityItem item,
        IReadOnlyDictionary<string, string> symbols)
    {
        if (item.InstrumentId is null
            || !symbols.TryGetValue(item.InstrumentId, out var symbol))
        {
            return item;
        }

        return item with { Symbol = symbol, Title = TitleFor(item.Type, symbol, item.Side) };
    }

    private static ActivityItem JournalItem(LedgerActivityItem row)
    {
        var type = TypeForReason(row.ReasonCode);
        return new ActivityItem(
            $"journal:{row.JournalId}",
            type,
            "completed",
            row.PostedAt,
            TitleFor(type, null),
            row.Amount,
            row.Currency,
            null,
            null,
            null,
            row.JournalId.ToString());
    }

    private static ActivityItem OrderItem(PracticeOrderActivity order)
    {
        var status = order.State switch
        {
            "open" => "pending",
            "filled" => "completed",
            "cancelled" => "cancelled",
            _ => "pending",
        };
        return new ActivityItem(
            $"order:{order.OrderId}",
            "trade",
            status,
            order.ActivityAt,
            TitleFor("trade", null, order.Side),
            order.CashAmount,
            order.CashAmount is null ? null : "USD",
            order.InstrumentId,
            null,
            order.Side,
            order.OrderId.ToString());
    }

    private static ActivityItem FundingItem(FundingActivityItem item)
    {
        var type = item.Kind == "deposit_intent" ? "deposit" : item.Kind;
        return new ActivityItem(
            $"{item.Kind}:{item.Id}",
            type,
            item.Status,
            item.At,
            TitleFor(type, null),
            item.Amount,
            item.Currency,
            null,
            null,
            null,
            item.Id.ToString());
    }

    private static ActivityItem GiftItem(GiftActivityItem item)
        => new(
            $"gift:{item.Id}",
            "gift",
            item.Status,
            item.At,
            TitleFor("gift", null),
            item.Amount,
            item.Currency,
            item.InstrumentId,
            null,
            item.Direction,
            item.Id.ToString());

    private static ActivityItem WalletItem(WalletsActivityItem item)
        => new(
            $"{item.Kind}:{item.Id}",
            "deposit",
            item.Status,
            item.At,
            TitleFor("deposit", null),
            item.Amount,
            item.Currency,
            null,
            item.AssetSymbol,
            null,
            item.Id.ToString());

    private async Task<ActivityDetail?> WalletDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var detail = await wallets.GetActivityDetailAsync(userId, id, cancellationToken);
        if (detail is null)
        {
            return null;
        }

        var item = new ActivityItem(
            $"{detail.Kind}:{detail.Id}",
            "deposit",
            detail.Status,
            detail.At,
            TitleFor("deposit", null),
            detail.UsdAmount ?? detail.Quantity,
            detail.UsdAmount is not null ? "USD" : detail.AssetSymbol,
            null,
            detail.AssetSymbol,
            null,
            detail.Id.ToString());

        var related = JsonSerializer.SerializeToElement(new
        {
            kind = detail.Kind,
            status = detail.Status,
            assetSymbol = detail.AssetSymbol,
            chainId = detail.ChainId,
            quantity = Money(detail.Quantity),
            usdAmount = Money(detail.UsdAmount),
            rate = detail.Rate,
            rateSource = detail.RateSource,
            confirmations = detail.Confirmations,
            requiredConfirmations = detail.RequiredConfirmations,
            detailCode = detail.DetailCode,
            createdAt = detail.CreatedAt,
            updatedAt = detail.UpdatedAt,
        });
        return new ActivityDetail(item, related);
    }

    private async Task<ActivityDetail?> GiftDetail(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var detail = await gifts.GetActivityDetailAsync(userId, id, cancellationToken);
        if (detail is null)
        {
            return null;
        }

        var symbols = await SymbolsFor(
            detail.InstrumentId is null ? [] : [detail.InstrumentId], cancellationToken);
        var item = new ActivityItem(
            $"gift:{detail.Id}",
            "gift",
            detail.Status,
            detail.At,
            TitleFor("gift", detail.InstrumentId is null ? null : symbols.GetValueOrDefault(detail.InstrumentId)),
            detail.Amount,
            detail.Currency,
            detail.InstrumentId,
            detail.InstrumentId is null ? null : symbols.GetValueOrDefault(detail.InstrumentId),
            detail.Direction,
            detail.Id.ToString());

        var related = JsonSerializer.SerializeToElement(new
        {
            kind = detail.Kind,
            status = detail.Status,
            direction = detail.Direction,
            amount = Money(detail.Amount),
            currency = detail.Currency,
            message = detail.Message,
            createdAt = detail.CreatedAt,
            expiresAt = detail.ExpiresAt,
            resolvedAt = detail.ResolvedAt,
        });
        return new ActivityDetail(item, related);
    }

    private static string TypeForReason(string reasonCode) =>
        ReasonTypes.TryGetValue(reasonCode, out var type) ? type : "other";

    private static string TitleFor(string type, string? symbol, string? side = null)
    {
        if (type == "trade" && symbol is not null)
        {
            return side == "sell" ? $"Sell {symbol}" : $"Buy {symbol}";
        }

        return type switch
        {
            "deposit" => "Deposit",
            "withdrawal" => "Withdrawal",
            "conversion" => "Currency conversion",
            "trade" => side == "sell" ? "Sell" : "Buy",
            "practice_credit" => "Practice credit",
            "practice_reset" => "Practice reset",
            "dividend" => "Dividend",
            "fee" => "Fee",
            "adjustment" => "Adjustment",
            "corporate_action" => "Corporate action",
            "gift" => "Gift",
            _ => "Activity",
        };
    }

    private static (IReadOnlySet<string>? include, IReadOnlySet<string>? exclude) JournalReasons(
        Book book,
        string? typeFilter)
    {
        var excluded = book == Book.Real
            ? AlwaysExcluded.Union(RealOnlyExcluded).ToHashSet(StringComparer.Ordinal)
            : AlwaysExcluded;

        if (typeFilter is null)
        {
            return (null, excluded);
        }

        if (typeFilter == "other")
        {
            var mapped = ReasonTypes.Keys.ToHashSet(StringComparer.Ordinal);
            var exclude = AllReasonCodes
                .Where(reason => !excluded.Contains(reason) && mapped.Contains(reason))
                .ToHashSet(StringComparer.Ordinal);
            return (null, exclude);
        }

        var include = AllReasonCodes
            .Where(reason => !excluded.Contains(reason) && TypeForReason(reason) == typeFilter)
            .ToHashSet(StringComparer.Ordinal);
        return include.Count == 0 ? (null, null) : (include, null);
    }

    private static IReadOnlyCollection<string>? FundingKinds(string? typeFilter) => typeFilter switch
    {
        null => null,
        "deposit" => ["deposit", "deposit_intent"],
        "withdrawal" => ["withdrawal"],
        "conversion" => ["conversion"],
        _ => [],
    };

    private static Dictionary<SourceKind, Position>? DecodeCursor(string? cursor)
    {
        var positions = new Dictionary<SourceKind, Position>();
        if (cursor is null)
        {
            return positions;
        }

        if (!CursorCodec.TryDecode(cursor, out var payload) || payload is null)
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            if (!document.RootElement.TryGetProperty("v", out var version)
                || version.ValueKind != JsonValueKind.Number
                || version.GetInt32() != 1
                || !document.RootElement.TryGetProperty("p", out var entries)
                || entries.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var property in entries.EnumerateObject())
            {
                var source = property.Name switch
                {
                    "j" => SourceKind.Journal,
                    "o" => SourceKind.Order,
                    "f" => SourceKind.Funding,
                    "g" => SourceKind.Gift,
                    "w" => SourceKind.Wallet,
                    _ => (SourceKind?)null,
                };
                if (source is null)
                {
                    continue;
                }

                var parts = property.Value.GetString()?.Split('|');
                if (parts is { Length: 2 }
                    && long.TryParse(parts[0], out var ticks)
                    && Guid.TryParse(parts[1], out var id))
                {
                    positions[source.Value] = new Position(
                        new DateTimeOffset(ticks, TimeSpan.Zero), id);
                }
            }

            return positions;
        }
        catch (JsonException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    private static string EncodeCursor(IReadOnlyDictionary<SourceKind, Position> positions)
    {
        var payload = new Dictionary<string, string>();
        foreach (var (source, position) in positions)
        {
            payload[source switch
            {
                SourceKind.Journal => "j",
                SourceKind.Order => "o",
                SourceKind.Funding => "f",
                SourceKind.Wallet => "w",
                _ => "g",
            }] = $"{position.At.UtcTicks}|{position.Id}";
        }

        return CursorCodec.Encode(JsonSerializer.Serialize(new { v = 1, p = payload }));
    }
}
