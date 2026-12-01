namespace AskVest.Modules.Insights.Source;

/// <summary>
/// Deterministic sample source for development and smoke. Items reference
/// catalog symbols so ticker linkage exercises the real path. Refused in
/// Production by configuration validation.
/// </summary>
internal sealed class FakeInsightSource(TimeProvider timeProvider) : IInsightSource
{
    public Task<IReadOnlyList<InsightSourceItem>> FetchAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var now = timeProvider.GetUtcNow();
        IReadOnlyList<InsightSourceItem> items =
        [
            new InsightSourceItem(
                "earnings", "fact",
                "Sample issuer schedules quarterly results call",
                "The issuer announced its next quarterly results call for the sample period.",
                null,
                "Sample Wire", "https://wire.example.com/earnings-sample",
                "fake-earnings-1", ["SHFX"], now.AddHours(-2)),
            new InsightSourceItem(
                "price_move", "fact",
                "Sample token moves sharply in regular session",
                "The sample token traded with an elevated daily move during the regular session.",
                null,
                "Sample Wire", "https://wire.example.com/move-sample",
                "fake-move-1", ["SHFX"], now.AddHours(-1)),
            new InsightSourceItem(
                "other", "interpretation",
                "Desk note: sample token demand outlook",
                "Our sample desk observes steady sample demand; this is opinion, not a forecast.",
                null,
                "Sample Desk", null,
                "fake-note-1", ["SAPL"], now.AddMinutes(-30)),
        ];
        return Task.FromResult(items);
    }
}
