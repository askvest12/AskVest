using AskVest.Modules.Notifications.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Notifications.Services;

/// <summary>
/// Cursor-paginated read of the caller's notifications, newest first, plus
/// the unread count that drives the bell dot.
/// </summary>
internal sealed class NotificationFeedService(NotificationsDbContext db, TimeProvider timeProvider)
{
    private const int MaxLimit = 100;

    public async Task<Result<NotificationFeedPage>> GetFeedAsync(
        Guid userId, bool unreadOnly, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(limit ?? 50, 1, MaxLimit);
        DateTimeOffset? cursorAt = null;
        Guid cursorId = Guid.Empty;
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var decoded = CursorCodec.TryDecode(cursor, out var payload) && payload is not null
                ? payload.Split('|')
                : null;
            if (decoded is null || decoded.Length != 2
                || !DateTimeOffset.TryParse(decoded[0], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var parsedAt)
                || !Guid.TryParse(decoded[1], out var parsedId))
            {
                return Result.Failure<NotificationFeedPage>(new Error(
                    ErrorCodes.ValidationFailed, "The cursor is not valid.", ErrorType.Validation));
            }

            cursorAt = parsedAt;
            cursorId = parsedId;
        }

        var query = db.Notifications.Where(item => item.UserId == userId);
        if (unreadOnly)
        {
            query = query.Where(item => item.ReadAt == null);
        }

        if (cursorAt is not null)
        {
            query = query.Where(item =>
                item.CreatedAt < cursorAt.Value
                || (item.CreatedAt == cursorAt.Value && item.Id.CompareTo(cursorId) < 0));
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);

        var hasMore = rows.Count > pageSize;
        var page = rows.Take(pageSize).ToList();
        var last = page.Count > 0 ? page[^1] : null;
        var unreadCount = await db.Notifications.CountAsync(
            item => item.UserId == userId && item.ReadAt == null, cancellationToken);

        return Result.Success<NotificationFeedPage>(new NotificationFeedPage(
            page.Select(item => new NotificationFeedItem(
                item.Id, item.Category, item.Book, item.Type, item.Title, item.Body,
                item.ReferenceType, item.ReferenceId, item.CreatedAt, item.ReadAt)).ToList(),
            hasMore && last is not null
                ? CursorCodec.Encode($"{last.CreatedAt:O}|{last.Id}")
                : null,
            hasMore,
            unreadCount));
    }

    public async Task<Result<int>> GetUnreadCountAsync(Guid userId, CancellationToken cancellationToken)
        => Result.Success<int>(await db.Notifications.CountAsync(
            item => item.UserId == userId && item.ReadAt == null, cancellationToken));

    public async Task<Result> MarkReadAsync(Guid userId, Guid notificationId, CancellationToken cancellationToken)
    {
        var item = await db.Notifications.FirstOrDefaultAsync(
            row => row.UserId == userId && row.Id == notificationId, cancellationToken);
        if (item is null)
        {
            return Result.Failure(new Error(
                ErrorCodes.ResourceNotFound, "The notification was not found.", ErrorType.NotFound));
        }

        if (item.ReadAt is null)
        {
            item.ReadAt = timeProvider.GetUtcNow();
            await db.SaveChangesAsync(cancellationToken);
        }

        return Result.Success();
    }

    public async Task<Result<int>> MarkAllReadAsync(Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow();
        var updated = await db.Notifications
            .Where(item => item.UserId == userId && item.ReadAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(item => item.ReadAt, now), cancellationToken);
        return Result.Success<int>(updated);
    }
}
