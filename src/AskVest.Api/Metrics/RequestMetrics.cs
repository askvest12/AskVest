using System.Collections.Concurrent;

namespace AskVest.Api.Metrics;

/// <summary>
/// In-process request counters for the /metrics endpoint. Counts only; no
/// user ids, amounts or payloads are recorded.
/// </summary>
internal sealed class RequestMetrics(TimeProvider timeProvider)
{
    private readonly ConcurrentDictionary<(string Route, int Status), long> _requests = new();

    public DateTimeOffset StartedAt { get; } = timeProvider.GetUtcNow();

    public void Record(string route, int statusCode)
        => _requests.AddOrUpdate((route, statusCode), 1, (_, count) => count + 1);

    public IReadOnlyDictionary<(string Route, int Status), long> Snapshot()
        => new Dictionary<(string, int), long>(_requests);
}
