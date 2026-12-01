# Phase 17 — Hardening and production readiness evidence

Scope: verify the whole system is secure, correct under load and operable.
No new features; this phase finds and fixes weaknesses.

## Step 1 verification results

| Area | Result |
|---|---|
| Authorization on every endpoint | `AnonymousEndpointGuard` architecture-enforced; ~150 endpoints inventoried, all behind auth policies or the documented anonymous allow-list (health, OpenAPI, webhook, diagnostics probe) |
| Rate limits / lockouts | Per-route policies (`strict` on support tickets, assistant hourly cap), per-gift claim lockout, login lockouts in Identity |
| Idempotency | `RequiresIdempotency` on all state-changing money/order/gift endpoints; webhook dedupe tables (`funding.webhook_events`, `compliance.kyc_webhook_events`); returns-secrets tag exempts token responses from replay storage |
| Scheduled jobs | Deposit/withdrawal pollers (leased cursors), market data poller, outbox dispatcher, portfolio snapshots, assistant retention, trading reconciliation, gift expiry, funding reserves — all lease-based and retry-safe |
| Logging / errors | Structured logs with `correlationId`; envelope error shape everywhere; banned-symbol rules keep secrets and PII out of logs |
| Metrics / alerting | No metrics pipeline exists; documented as an honest gap (see below) |
| Backups / restore | Verified live: `pg_dump -Fc` + `pg_restore` into a clean database reproduced journals (43), users (28), orders, messages. Procedure in `docs/ops-runbook.md` |
| Environment separation | Compose dev vs smoke override; production guidance in `docs/deployment.md`; secrets via env vars, none in repo |
| CI | `.github/workflows/ci.yml`: locked restore, build, unit+architecture+integration tests, catalog/learning validation, `dotnet list package --vulnerable`, full smoke stack + smoke tests |
| Retention / deletion | `DeletionService` (request → grace → anonymize) with `IDeletionBlocker`s; assistant retention job; financial records retained per module rules |
| API docs | `docs/design/*` updated each phase; OpenAPI served when enabled |

## Dependency vulnerability scan

`dotnet list AskVest.slnx package --vulnerable --include-transitive`: **zero
vulnerable packages** across all 23 projects (run 2026-12-01).

## Live verification on the smoke stack

- **Ledger append-only proven at the DB role**: `askvest_app` grants on
  `ledger.journals` and `ledger.journal_entries` are `INSERT,SELECT` only —
  UPDATE/DELETE are impossible even if application code tried. Verified via
  `information_schema.role_table_grants`.
- **Real-mode journey re-run** (`scripts/phase-12-trading-evidence.sh`, exit 0):
  signup → verify email → consents → country → KYC webhook approve → lesson →
  PIN → quote → grant → order executed → portfolio → sell → withdrawal hold.
- **Practice-mode journey re-run** (`scripts/phase-6-practice-evidence.sh`,
  exit 0): signup → practice balance → buy → sell → positions → balances.
- **Chaos check**: `docker compose restart postgres` — API `/health/ready`
  returned 200 within seconds of DB recovery; journal count intact (43
  journals, 104 entries), no `needs_reconciliation` withdrawals.
- **Load spot-check**: 50 concurrent `/health/ready` all 200 in ~0.5s total;
  catalog/portfolio paths exercised by the journey scripts. No dedicated load
  tooling exists — recorded as a gap.

## Bug found and fixed this phase

`TradingReconciliationService` deduplicated findings with a string key built by
interpolating `decimal` amounts. Postgres returns numerics at a different scale
than the gateway snapshot, so keys never matched and the job wrote a duplicate
finding row every minute (279 rows accumulated in ~40 minutes of smoke
runtime). Fixed by keying the dedupe set on a decimal tuple (numeric
equality ignores scale). Trading suite re-run: 18/18 pass.

## Follow-up hardening (same phase, second pass)

- **Findings retention**: `Trading:FindingsRetentionDays` (default 30) added;
  the reconciliation job sweeps once per ~20h under the same advisory lock,
  deleting findings older than the window except the newest per (kind, asset)
  so the current mismatch state stays visible. Covered by
  `Findings_Retention_Keeps_Newest_Per_Asset_And_Deletes_The_Rest`.
- **`GET /metrics`**: Prometheus text exposition, anonymous, aggregate-only.
  Exposes uptime, per-route request counters, trading reconciliation findings
  (24h) and active kill switches via `ITradingOperator`. Best-effort: module
  gauges are skipped if the module is down. Added to the anonymous allow-list.
  Verified live on the smoke stack.
- **`docs/alerting.md`**: metric contract plus suggested Prometheus alert
  rules (API down, readiness, 5xx rate, reconciliation findings, kill switch,
  stale scrape) and log-based alerts until a log pipeline exists.
- **`scripts/load-probe.sh`**: concurrency probe reporting status counts and
  p50/p95/max latency. Smoke run: 100 requests x20 concurrency on
  `/health/ready`, catalog (401s), `/metrics` — all correct, p95 < 100ms.
- **CI**: kept `workflow_dispatch`-only per user decision (GitHub Actions
  minutes exhausted); `ci.yml` carries a comment showing the exact
  `push`/`pull_request` trigger block to restore when billing allows.
- **Provider chaos**: scenario toggles already exist for every fake provider
  (trading gateway, funding, FX, market data, wallets custody/screening,
  assistant) via `POST /api/v1/diagnostics/*`; covered by module tests.

## Honest gaps

- `/metrics` is in-process only: counters reset on restart and there is one
  series per API instance (fine at one instance; needs aggregation if scaled).
  Business gauges exist only for trading; other modules would need contracts.
- No metrics retention, dashboards or paging integration — the endpoint and
  `docs/alerting.md` rules are the contract a scraper consumes.
- Load probe is smoke-level; real capacity numbers need k6/locust on staging.
- Chaos coverage: Postgres restart verified live; provider-outage scenarios
  are probe-driven and test-covered but were not re-run end-to-end this pass.
- `trading.reconciliation_findings` keeps the newest row per (kind, asset)
  forever by design; resolved mismatches leave their last row visible.
- CI runs on `workflow_dispatch` only until GitHub Actions billing is fixed.
- T-bills remain a catalog kind only; the ProsperaVest comparison and the
  product decisions it raises are recorded in `docs/backlog.md`.
