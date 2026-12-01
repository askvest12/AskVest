namespace AskVest.Modules.Portfolio.Contracts;

/// <summary>
/// One page of the activity feed. NextCursor is null when the feed is
/// exhausted; an empty feed returns an empty Items list, not an error.
/// </summary>
public sealed record ActivityPage(
    IReadOnlyList<ActivityItem> Items,
    string? NextCursor,
    bool HasMore);
