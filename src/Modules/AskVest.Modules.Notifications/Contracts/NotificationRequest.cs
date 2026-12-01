namespace AskVest.Modules.Notifications.Contracts;

/// <summary>
/// One notification to record for a user. DedupeKey makes repeat delivery of
/// the same event a no-op so retried flows never duplicate a notification.
/// </summary>
public sealed record NotificationRequest(
    Guid UserId,
    string Type,
    string Category,
    string Book,
    string Title,
    string Body,
    string? ReferenceType,
    string? ReferenceId,
    string DedupeKey);
