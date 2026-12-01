using AskVest.Modules.Insights.Contracts;
using AskVest.Modules.Insights.Persistence;
using AskVest.SharedKernel;
using Microsoft.EntityFrameworkCore;

namespace AskVest.Modules.Insights.Services;

internal sealed class InsightsOperatorService(InsightsDbContext db, TimeProvider timeProvider)
    : IInsightsOperator
{
    public async Task<Result> UnpublishAsync(Guid insightId, CancellationToken cancellationToken = default)
        => await SetStatusAsync(insightId, "unpublished", cancellationToken);

    public async Task<Result> RepublishAsync(Guid insightId, CancellationToken cancellationToken = default)
        => await SetStatusAsync(insightId, "published", cancellationToken);

    private async Task<Result> SetStatusAsync(Guid insightId, string status, CancellationToken cancellationToken)
    {
        var insight = await db.Insights.FirstOrDefaultAsync(
            candidate => candidate.Id == insightId, cancellationToken);
        if (insight is null)
        {
            return Result.Failure(new Error(
                ErrorCodes.ResourceNotFound, "The insight was not found.", ErrorType.NotFound));
        }

        if (insight.Status == status)
        {
            return Result.Success();
        }

        insight.Status = status;
        insight.UpdatedAt = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);
        return Result.Success();
    }
}
