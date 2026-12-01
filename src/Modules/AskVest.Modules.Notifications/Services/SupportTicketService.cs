using AskVest.Modules.Notifications.Persistence;
using AskVest.Modules.Notifications.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Notifications.Services;

/// <summary>
/// In-house support tickets. Creation is rate limited at the endpoint; reads
/// are owner-scoped so another user's ticket answers not_found.
/// </summary>
internal sealed class SupportTicketService(NotificationsDbContext db, TimeProvider timeProvider)
{
    private const int MaxLimit = 100;
    private static readonly HashSet<string> Categories = new(StringComparer.Ordinal)
    {
        "account", "funding", "trading", "technical", "other",
    };

    public async Task<Result<SupportTicketItem>> CreateAsync(
        Guid userId, string category, string message, CancellationToken cancellationToken)
    {
        if (!Categories.Contains(category)
            || string.IsNullOrWhiteSpace(message) || message.Length > 4000)
        {
            return Result.Failure<SupportTicketItem>(new Error(
                ErrorCodes.ValidationFailed, "The support request is not valid.", ErrorType.Validation));
        }

        var now = timeProvider.GetUtcNow();
        var ticket = new SupportTicket
        {
            Id = Guid.CreateVersion7(),
            UserId = userId,
            Category = category,
            Message = message.Trim(),
            Status = "open",
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.SupportTickets.Add(ticket);
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success<SupportTicketItem>(ToItem(ticket));
    }

    public async Task<Result<SupportTicketPage>> ListAsync(
        Guid userId, string? cursor, int? limit, CancellationToken cancellationToken)
    {
        var pageSize = Math.Clamp(limit ?? 50, 1, MaxLimit);
        var query = db.SupportTickets.Where(item => item.UserId == userId);
        if (!string.IsNullOrWhiteSpace(cursor))
        {
            var decoded = CursorCodec.TryDecode(cursor, out var payload) && payload is not null
                ? payload.Split('|')
                : null;
            if (decoded is null || decoded.Length != 2
                || !DateTimeOffset.TryParse(decoded[0], System.Globalization.CultureInfo.InvariantCulture,
                    System.Globalization.DateTimeStyles.RoundtripKind, out var cursorAt)
                || !Guid.TryParse(decoded[1], out var cursorId))
            {
                return Result.Failure<SupportTicketPage>(new Error(
                    ErrorCodes.ValidationFailed, "The cursor is not valid.", ErrorType.Validation));
            }

            query = query.Where(item =>
                item.CreatedAt < cursorAt
                || (item.CreatedAt == cursorAt && item.Id.CompareTo(cursorId) < 0));
        }

        var rows = await query
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.Id)
            .Take(pageSize + 1)
            .ToListAsync(cancellationToken);
        var hasMore = rows.Count > pageSize;
        var page = rows.Take(pageSize).ToList();
        var last = page.Count > 0 ? page[^1] : null;
        return Result.Success<SupportTicketPage>(new SupportTicketPage(
            page.Select(ToItem).ToList(),
            hasMore && last is not null
                ? CursorCodec.Encode($"{last.CreatedAt:O}|{last.Id}")
                : null,
            hasMore));
    }

    public async Task<Result<SupportTicketItem>> GetAsync(
        Guid userId, Guid ticketId, CancellationToken cancellationToken)
    {
        var ticket = await db.SupportTickets.AsNoTracking()
            .FirstOrDefaultAsync(item => item.UserId == userId && item.Id == ticketId, cancellationToken);
        return ticket is null
            ? Result.Failure<SupportTicketItem>(new Error(
                ErrorCodes.ResourceNotFound, "The support ticket was not found.", ErrorType.NotFound))
            : Result.Success<SupportTicketItem>(ToItem(ticket));
    }

    private static SupportTicketItem ToItem(SupportTicket ticket)
        => new(ticket.Id, ticket.Category, ticket.Message, ticket.Status,
            ticket.CreatedAt, ticket.UpdatedAt);
}
