namespace AskVest.Modules.Notifications.Services;

public sealed record SupportTicketItem(
    Guid Id,
    string Category,
    string Message,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
