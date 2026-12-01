namespace AskVest.Modules.Insights;

public static class InsightsEndpointsExtensions
{
    public static void MapInsightsEndpoints(this Microsoft.AspNetCore.Routing.RouteGroupBuilder api)
        => Endpoints.InsightsEndpoints.Map(api);
}
