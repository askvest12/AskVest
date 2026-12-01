namespace AskVest.Modules.Notifications.Services;

public sealed record NotificationFeedItem(
    Guid Id,
    string Category,
    string Book,
    string Type,
    string Title,
    string Body,
    string? ReferenceType,
    string? ReferenceId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ReadAt);
