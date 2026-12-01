using AskVest.SharedKernel;

namespace AskVest.Modules.Insights.Contracts;

/// <summary>
/// Operator surface for the insights feed. Not reachable over HTTP; used by
/// tooling to pull an item quickly.
/// </summary>
public interface IInsightsOperator
{
    Task<Result> UnpublishAsync(Guid insightId, CancellationToken cancellationToken = default);

    Task<Result> RepublishAsync(Guid insightId, CancellationToken cancellationToken = default);
}
