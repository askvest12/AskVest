using AskVest.Modules.Notifications.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Modules.Notifications.Endpoints;

public static class NotificationEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/notifications").WithTags("Notifications");

        group.MapGet("", GetFeed)
            .WithName("GetNotifications")
            .WithSummary("The caller's notifications, newest first, with the unread count for the bell dot.");

        group.MapGet("/unread-count", GetUnreadCount)
            .WithName("GetNotificationUnreadCount")
            .WithSummary("Unread notification count.");

        group.MapPost("/{id:guid}/read", MarkRead)
            .WithName("MarkNotificationRead")
            .WithSummary("Mark one notification read. Naturally idempotent: repeating is a harmless success.")
            .WithMetadata(new IdempotencyExemptAttribute());

        group.MapPost("/read-all", MarkAllRead)
            .WithName("MarkAllNotificationsRead")
            .WithSummary("Mark every notification read. Naturally idempotent.")
            .WithMetadata(new IdempotencyExemptAttribute());

        group.MapGet("/preferences", GetPreferences)
            .WithName("GetNotificationPreferences")
            .WithSummary("Per-category notification preferences; security is always enabled.");

        group.MapPut("/preferences", SetPreferences)
            .WithName("SetNotificationPreferences")
            .WithSummary("Replace per-category preferences. Set semantics: repeating is a harmless success.")
            .WithMetadata(new IdempotencyExemptAttribute());
    }

    private static async Task<IResult> GetFeed(
        HttpContext httpContext,
        NotificationFeedService feed,
        bool? unread = null,
        string? cursor = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var result = await feed.GetFeedAsync(
            CurrentUserId(httpContext), unread ?? false, cursor, limit, cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(result.Value, "Notifications loaded.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> GetUnreadCount(
        HttpContext httpContext,
        NotificationFeedService feed,
        CancellationToken cancellationToken)
    {
        var result = await feed.GetUnreadCountAsync(CurrentUserId(httpContext), cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(new { unreadCount = result.Value }, "Unread count loaded.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> MarkRead(
        HttpContext httpContext,
        Guid id,
        NotificationFeedService feed,
        CancellationToken cancellationToken)
    {
        var result = await feed.MarkReadAsync(CurrentUserId(httpContext), id, cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(new { marked = 1 }, "Notification marked read.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> MarkAllRead(
        HttpContext httpContext,
        NotificationFeedService feed,
        CancellationToken cancellationToken)
    {
        var result = await feed.MarkAllReadAsync(CurrentUserId(httpContext), cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(new { marked = result.Value }, "Notifications marked read.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> GetPreferences(
        HttpContext httpContext,
        NotificationPreferenceService preferences,
        CancellationToken cancellationToken)
    {
        var items = await preferences.GetAsync(CurrentUserId(httpContext), cancellationToken);
        return NotificationsResults.Ok(new { preferences = items }, "Preferences loaded.", httpContext);
    }

    private static async Task<IResult> SetPreferences(
        HttpContext httpContext,
        NotificationPreferenceService preferences,
        SetPreferencesRequest? request,
        CancellationToken cancellationToken)
    {
        if (request?.Preferences is null)
        {
            return NotificationsResults.Error(new Error(
                ErrorCodes.ValidationFailed, "The preferences are not valid.", ErrorType.Validation), httpContext);
        }

        var map = request.Preferences
            .GroupBy(item => item.Category ?? string.Empty, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last().Enabled, StringComparer.Ordinal);
        var result = await preferences.SetAsync(CurrentUserId(httpContext), map, cancellationToken);
        return result.IsSuccess
            ? NotificationsResults.Ok(new { updated = true }, "Preferences saved.", httpContext)
            : NotificationsResults.Error(result.Error!, httpContext);
    }

    private static Guid CurrentUserId(HttpContext httpContext)
        => Guid.Parse(httpContext.User.FindFirst("sub")?.Value
            ?? throw new InvalidOperationException("The authenticated user id is missing."));
}
