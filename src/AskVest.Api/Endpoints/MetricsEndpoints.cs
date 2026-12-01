using System.Text;
using AskVest.Api;
using AskVest.Api.Metrics;
using AskVest.Modules.Trading.Contracts;
using Microsoft.AspNetCore.Routing;

namespace AskVest.Api.Endpoints;

internal static class MetricsEndpoints
{
    public static void MapMetricsEndpoints(this WebApplication app)
    {
        app.MapGet("/metrics", async (HttpContext httpContext, RequestMetrics metrics, TimeProvider timeProvider, CancellationToken cancellationToken) =>
        {
            var builder = new StringBuilder();
            builder.Append("# HELP askvest_uptime_seconds Seconds since the API process started.\n");
            builder.Append("# TYPE askvest_uptime_seconds gauge\n");
            builder.Append("askvest_uptime_seconds ")
                .Append((timeProvider.GetUtcNow() - metrics.StartedAt).TotalSeconds.ToString("0", System.Globalization.CultureInfo.InvariantCulture))
                .Append('\n');

            builder.Append("# HELP askvest_http_requests_total HTTP requests by route template and status.\n");
            builder.Append("# TYPE askvest_http_requests_total counter\n");
            foreach (var ((route, status), count) in metrics.Snapshot().OrderBy(pair => pair.Key.Route).ThenBy(pair => pair.Key.Status))
            {
                builder.Append("askvest_http_requests_total{route=\"")
                    .Append(Escape(route)).Append("\",status=\"").Append(status).Append("\"} ")
                    .Append(count).Append('\n');
            }

            try
            {
                var trading = httpContext.RequestServices.GetRequiredService<ITradingOperator>();
                var findings = await trading.GetReconciliationFindingsAsync(500, cancellationToken);
                var recentFindings = findings.Count(finding => finding.CreatedAt >= timeProvider.GetUtcNow().AddHours(-24));
                var activeSwitches = (await trading.ListKillSwitchesAsync(cancellationToken))
                    .Count(switchState => switchState.ReleasedAt is null);

                builder.Append("# HELP askvest_trading_reconciliation_findings_24h Gateway-versus-ledger mismatches in the last 24 hours.\n");
                builder.Append("# TYPE askvest_trading_reconciliation_findings_24h gauge\n");
                builder.Append("askvest_trading_reconciliation_findings_24h ").Append(recentFindings).Append('\n');
                builder.Append("# HELP askvest_trading_kill_switches_active Engaged kill switches (null instrument id is global).\n");
                builder.Append("# TYPE askvest_trading_kill_switches_active gauge\n");
                builder.Append("askvest_trading_kill_switches_active ").Append(activeSwitches).Append('\n');
            }
            catch (Exception)
            {
                // Metrics must never fail the scrape; module gauges are best-effort.
            }

            return Results.Text(builder.ToString(), "text/plain; version=0.0.4");
        }).AllowAnonymous().ExcludeFromDescription();
    }

    private static string Escape(string value)
        => value.Replace("\\", "\\\\", StringComparison.Ordinal)
            .Replace("\"", "\\\"", StringComparison.Ordinal)
            .Replace("\n", "\\n", StringComparison.Ordinal);
}
