using AskVest.Api.Metrics;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Api;

internal static class MetricsMiddlewareExtensions
{
    public static IApplicationBuilder UseMetricsCounting(this IApplicationBuilder app)
        => app.Use(async (context, next) =>
        {
            await next(context);
            var route = context.GetEndpoint() is RouteEndpoint endpoint
                ? endpoint.RoutePattern.RawText ?? "unmatched"
                : "unmatched";
            context.RequestServices.GetRequiredService<RequestMetrics>()
                .Record(route, context.Response.StatusCode);
        });
}
