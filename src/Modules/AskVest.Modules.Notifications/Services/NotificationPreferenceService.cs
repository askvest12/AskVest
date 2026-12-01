using AskVest.Modules.Notifications.Contracts;
using AskVest.Modules.Notifications.Persistence;
using AskVest.Modules.Notifications.Persistence.Entities;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Notifications.Services;

/// <summary>
/// Per-category notification preferences. Every category defaults to enabled;
/// the security category is transactional and can never be disabled.
/// </summary>
internal sealed class NotificationPreferenceService(NotificationsDbContext db, TimeProvider timeProvider)
{
    public async Task<IReadOnlyList<NotificationPreferenceItem>> GetAsync(
        Guid userId, CancellationToken cancellationToken)
    {
        var stored = await db.NotificationPreferences
            .Where(item => item.UserId == userId)
            .ToDictionaryAsync(item => item.Category, item => item.Enabled, cancellationToken);
        return NotificationCategories.All
            .Select(category => new NotificationPreferenceItem(
                category,
                category == NotificationCategories.Security || !stored.TryGetValue(category, out var enabled) || enabled))
            .ToList();
    }

    public async Task<Result> SetAsync(
        Guid userId, IReadOnlyDictionary<string, bool> preferences, CancellationToken cancellationToken)
    {
        foreach (var category in preferences.Keys)
        {
            if (!NotificationCategories.All.Contains(category, StringComparer.Ordinal))
            {
                return Result.Failure(new Error(
                    ErrorCodes.ValidationFailed, "The category is not valid.", ErrorType.Validation));
            }
        }

        if (preferences.TryGetValue(NotificationCategories.Security, out var securityEnabled) && !securityEnabled)
        {
            return Result.Failure(new Error(
                ErrorCodes.BusinessRuleViolated,
                "Security notifications cannot be disabled.",
                ErrorType.BusinessRule));
        }

        var now = timeProvider.GetUtcNow();
        var stored = await db.NotificationPreferences
            .Where(item => item.UserId == userId)
            .ToListAsync(cancellationToken);
        foreach (var (category, enabled) in preferences)
        {
            var row = stored.FirstOrDefault(item => item.Category == category);
            if (row is null)
            {
                db.NotificationPreferences.Add(new NotificationPreference
                {
                    UserId = userId,
                    Category = category,
                    Enabled = enabled,
                    UpdatedAt = now,
                });
            }
            else
            {
                row.Enabled = enabled;
                row.UpdatedAt = now;
            }
        }

        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
