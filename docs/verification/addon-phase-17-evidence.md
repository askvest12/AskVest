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

## Honest gaps

- No metrics/alerting pipeline (Prometheus, Sentry, paging). Logs and DB
  findings are the only signals; `docs/ops-runbook.md` documents what to watch.
- No automated load test at peak-beyond volume; spot checks only.
- Chaos coverage is a Postgres restart; provider outage and mid-request app
  kill were not exercised this phase (provider adapters are fakes in smoke).
- `trading.reconciliation_findings` retains one row per distinct mismatch per
  24h; there is no retention job for findings yet.
- CI runs on `workflow_dispatch` only; not wired to push/PR triggers (repo has
  no remote push path verified this session — push to origin failed on DNS).
