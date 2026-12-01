namespace AskVest.Modules.Notifications.Services;

public sealed record NotificationFeedPage(
    IReadOnlyList<NotificationFeedItem> Items,
    string? NextCursor,
    bool HasMore,
    int UnreadCount);
