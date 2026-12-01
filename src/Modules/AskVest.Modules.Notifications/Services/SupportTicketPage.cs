namespace AskVest.Modules.Notifications.Services;

public sealed record SupportTicketPage(
    IReadOnlyList<SupportTicketItem> Items,
    string? NextCursor,
    bool HasMore);
