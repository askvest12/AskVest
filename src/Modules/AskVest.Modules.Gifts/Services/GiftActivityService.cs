using AskVest.Modules.Catalog.Contracts;
using AskVest.Modules.Gifts.Contracts;
using AskVest.Modules.Gifts.Persistence;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Gifts.Services;

/// <summary>
/// The caller-scoped activity read surface. Rows where the user is sender
/// or recipient appear once, with Direction telling them which side they
/// are on. Counterparty identities and claim material never leave.
/// </summary>
public sealed class GiftActivityService(GiftsDbContext db, ICatalog catalog) : IGiftsActivity
{
    public async Task<IReadOnlyList<GiftActivityItem>> ListActivityAsync(
        Guid userId,
        DateTimeOffset? before,
        Guid? beforeId,
        int limit,
        CancellationToken cancellationToken = default)
    {
        var query = db.Gifts.AsNoTracking()
            .Where(row => row.SenderUserId == userId || row.RecipientUserId == userId);
        if (before is not null)
        {
            query = query.Where(row =>
                row.CreatedAt < before.Value
                || (beforeId != null
                    && row.CreatedAt == before.Value
                    && row.Id.CompareTo(beforeId.Value) < 0));
        }

        var rows = await query
            .OrderByDescending(row => row.CreatedAt)
            .ThenByDescending(row => row.Id)
            .Take(Math.Clamp(limit, 1, 50))
            .ToListAsync(cancellationToken);

        return rows.Select(row => new GiftActivityItem(
            "gift",
            row.Id,
            row.CreatedAt,
            FeedStatus(row.Status),
            row.SenderUserId == userId ? "sent" : "received",
            row.Amount,
            row.AssetCode,
            row.InstrumentId)).ToList();
    }

    public async Task<GiftActivityDetail?> GetActivityDetailAsync(
        Guid userId, Guid id, CancellationToken cancellationToken)
    {
        var row = await db.Gifts.AsNoTracking()
            .FirstOrDefaultAsync(
                item => item.Id == id
                    && (item.SenderUserId == userId || item.RecipientUserId == userId),
                cancellationToken);
        if (row is null)
        {
            return null;
        }

        string? symbol = null;
        if (row.InstrumentId is not null)
        {
            var instrument = await catalog.FindInstrumentAsync(row.InstrumentId, cancellationToken);
            symbol = instrument?.Symbol;
        }

        return new GiftActivityDetail(
            "gift",
            row.Id,
            row.ResolvedAt ?? row.ClaimedAt ?? row.CreatedAt,
            row.CreatedAt,
            FeedStatus(row.Status),
            row.SenderUserId == userId ? "sent" : "received",
            row.Amount,
            row.AssetCode,
            row.InstrumentId,
            symbol,
            row.Message,
            row.ExpiresAt,
            row.ResolvedAt);
    }

    private static string FeedStatus(string status)
        => status == "claimed" ? "completed" : status;
}
