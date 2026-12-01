using AskVest.Modules.Notifications.Contracts;
using AskVest.Modules.Notifications.Persistence;
using AskVest.Modules.Notifications.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace AskVest.Modules.Notifications.Services;

/// <summary>
/// Single write path for in-app notifications. A repeated DedupeKey for the
/// same user is a successful no-op so retried flows never duplicate a card.
/// Push delivery is intentionally absent: no provider is configured.
/// </summary>
internal sealed class NotificationWriter(
    NotificationsDbContext db,
    TimeProvider timeProvider,
    ILogger<NotificationWriter> logger) : INotifications
{
    public async Task<Result> NotifyAsync(NotificationRequest request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.DedupeKey) || request.DedupeKey.Length > 256
            || !NotificationCategories.All.Contains(request.Category, StringComparer.Ordinal)
            || !NotificationBooks.All.Contains(request.Book, StringComparer.Ordinal)
            || string.IsNullOrWhiteSpace(request.Title) || request.Title.Length > 256
            || string.IsNullOrWhiteSpace(request.Body) || request.Body.Length > 2048)
        {
            return Result.Failure(new Error(
                ErrorCodes.ValidationFailed, "The notification request is not valid.", ErrorType.Validation));
        }

        var exists = await db.Notifications.AnyAsync(
            item => item.UserId == request.UserId && item.DedupeKey == request.DedupeKey,
            cancellationToken);
        if (exists)
        {
            return Result.Success();
        }

        db.Notifications.Add(new Notification
        {
            Id = Guid.CreateVersion7(),
            UserId = request.UserId,
            Category = request.Category,
            Book = request.Book,
            Type = request.Type,
            Title = request.Title,
            Body = request.Body,
            ReferenceType = request.ReferenceType,
            ReferenceId = request.ReferenceId,
            DedupeKey = request.DedupeKey,
            CreatedAt = timeProvider.GetUtcNow(),
        });

        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateException exception) when (exception.InnerException is PostgresException { SqlState: "23505" })
        {
            foreach (var entry in db.ChangeTracker.Entries<Notification>()
                .Where(entry => entry.State == EntityState.Added).ToList())
            {
                entry.State = EntityState.Detached;
            }

            logger.LogInformation("Notification dedupe key already stored.");
            return Result.Success();
        }
    }
}
