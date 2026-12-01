# Alerting

The API exposes a Prometheus-compatible scrape endpoint at `GET /metrics`
(text format 0.0.4, anonymous — aggregate counters and gauges only, no user
data). Point Prometheus or any scraper at it; the endpoint is best-effort and
never fails the scrape if a module is down.

## Metrics exposed

| Metric | Type | Meaning |
|---|---|---|
| `askvest_uptime_seconds` | gauge | Seconds since process start. A drop to 0 means a restart. |
| `askvest_http_requests_total{route,status}` | counter | Requests by route template and HTTP status. |
| `askvest_trading_reconciliation_findings_24h` | gauge | Gateway-vs-ledger mismatches recorded in the last 24h. |
| `askvest_trading_kill_switches_active` | gauge | Engaged kill switches (operator contract). |

Process/runtime metrics (CPU, memory, GC, ASP.NET request duration) come from
the host or an OpenTelemetry sidecar; this endpoint covers application-level
signals only.

## Suggested alert rules

```yaml
- alert: ApiDown
  expr: up{job="askvest-api"} == 0
  for: 2m
  labels: {severity: critical}

- alert: ReadinessFailing
  expr: probe_success{job="askvest-api"} == 0
  for: 2m
  labels: {severity: critical}

- alert: ErrorRateHigh
  expr: |
    sum(rate(askvest_http_requests_total{status=~"5.."}[5m]))
      / sum(rate(askvest_http_requests_total[5m])) > 0.05
  for: 10m
  labels: {severity: warning}

- alert: ReconciliationFindings
  expr: askvest_trading_reconciliation_findings_24h > 0
  for: 0m
  labels: {severity: critical}
  annotations:
    summary: "Trading reconciliation recorded a gateway-vs-ledger mismatch."

- alert: KillSwitchEngaged
  expr: askvest_trading_kill_switches_active > 0
  for: 0m
  labels: {severity: info}
  annotations:
    summary: "A trading kill switch is engaged; verify it is intentional."

- alert: MetricsStale
  expr: time() - timestamp(askvest_uptime_seconds) > 120
  for: 5m
  labels: {severity: warning}
  annotations:
    summary: "The API stopped being scraped; check the scrape target."
```

## Log-based alerts (until a log pipeline exists)

Watch structured logs for these message templates:

- `Trading reconciliation recorded {Count} discrepancies.` — same signal as
  the findings gauge; page on any occurrence.
- `Trading reconciliation cycle failed unexpectedly.` — the job retries next
  tick; alert if it repeats.
- `Ledger reconciliation` drift warnings — balances diverging from journal
  replay is a money-integrity event.
- Funding `needs_reconciliation` states and webhook signature failures.
- `assistant.budget_exceeded` / `rate_limit.exceeded` spikes (abuse signal).

## What is NOT covered

- No metrics retention, dashboards or paging integration is provisioned;
  this endpoint and the rules above are the contract a scraper consumes.
- Business gauges exist only for trading; funding/portfolio/notification
  depth metrics would need module contracts and are recorded in
  `docs/backlog.md`.
