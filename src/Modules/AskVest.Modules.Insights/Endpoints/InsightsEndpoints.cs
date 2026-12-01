using AskVest.Modules.Insights.Services;
using AskVest.SharedKernel;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Modules.Insights.Endpoints;

public static class InsightsEndpoints
{
    public static void Map(RouteGroupBuilder api)
    {
        var group = api.MapGroup("/insights").WithTags("Insights");

        group.MapGet("", GetFeed)
            .WithName("GetInsightsFeed")
            .WithSummary("Published market insights. Personalised mode boosts items linked to the caller's holdings and watchlist.");

        group.MapGet("/{id:guid}", GetItem)
            .WithName("GetInsight")
            .WithSummary("One published insight by id.");
    }

    private static async Task<IResult> GetFeed(
        HttpContext httpContext,
        InsightFeedService feed,
        string? kind = null,
        string? instrumentId = null,
        bool personalized = false,
        string? cursor = null,
        int? limit = null,
        CancellationToken cancellationToken = default)
    {
        var result = await feed.GetFeedAsync(
            CurrentUserId(httpContext), kind, instrumentId, personalized, cursor, limit, cancellationToken);
        return result.IsSuccess
            ? InsightsResults.Ok(result.Value, "Insights loaded.", httpContext)
            : InsightsResults.Error(result.Error!, httpContext);
    }

    private static async Task<IResult> GetItem(
        HttpContext httpContext,
        InsightFeedService feed,
        Guid id,
        CancellationToken cancellationToken)
    {
        var item = await feed.GetItemAsync(id, cancellationToken);
        if (item is null)
        {
            return InsightsResults.Error(new Error(
                ErrorCodes.ResourceNotFound, "The insight was not found.", ErrorType.NotFound), httpContext);
        }

        return InsightsResults.Ok(
            new { disclaimer = InsightFeedService.Disclaimer, insight = item },
            "Insight loaded.", httpContext);
    }

    private static Guid CurrentUserId(HttpContext httpContext)
        => Guid.Parse(httpContext.User.FindFirst("sub")!.Value);
}
