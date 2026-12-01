namespace AskVest.Modules.Insights.Services;

internal sealed record InsightFeedPage(
    string Disclaimer,
    IReadOnlyList<InsightFeedItem> Items,
    string? NextCursor,
    bool HasMore);
