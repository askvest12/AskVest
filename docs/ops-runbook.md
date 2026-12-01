# Operations runbook

Short procedures for the incidents most likely to need them. All commands assume
the production deployment described in `docs/deployment.md` (single API instance,
managed or compose Postgres, migrator run out-of-band).

## Monitoring baseline

- `GET /health/live` - process is up. `GET /health/ready` - dependencies (DB)
  reachable. Alert if ready fails for more than 2 consecutive minutes.
- `GET /metrics` - Prometheus text exposition: uptime, per-route request
  counters, trading reconciliation findings (24h) and active kill switches.
  Suggested alert rules live in `docs/alerting.md`.
- Structured logs carry a `correlationId` per request; search by it first.
- Reconciliation findings land in `trading.reconciliation_findings` (gateway vs
  ledger) and funding states `needs_reconciliation`. Any new row is an alert.
- Audit events: `assistant.audit_events`, `funding.funding_events`,
  `trading.trading_events`, `compliance.compliance_events`,
  `notifications.notifications` (dedupe-keyed).

## Provider down (funding or market data)

1. Check `/health/ready` and provider adapter logs. The pollers use leases and
   retry; deposits and withdrawals pause in `pending`/`processing` states.
2. Do not release funds on uncertainty: withdrawals stay held until the
   provider answers definitively. `needs_reconciliation` preserves holds.
3. When the provider recovers, the pollers resume automatically. Verify with
   the funding reconciliation endpoint and the reserves check.
4. If the outage is prolonged, consider the funding pause controls
   (`funding_pauses`) and the trading kill switch (below).

## Reconciliation mismatch

1. Query `trading.reconciliation_findings` for the newest rows; note
   `kind` (`cash`/`position`), `asset_code`, `gateway_amount`, `local_amount`.
2. Compare against `ledger.journals`/`journal_entries` for the asset and
   `trading.orders` for executed fills. The ledger is append-only; journals and
   journal entries cannot be updated or deleted by the app role.
3. `account_balances` is a maintained projection; the ledger reconciliation
   job recomputes balances from journal entries and reports drift.
4. Never hand-edit ledger rows. If a journal was posted in error, post a
   reversing journal through the ledger service with a documented reason code.
5. Record the incident, the finding ids and the resolution in the release
   notes or incident log.

## Suspected account takeover

1. Revoke sessions: the identity module supports session revocation; force
   logout for the account and require re-authentication.
2. Check `compliance.compliance_events` and `funding.funding_events` for
   unexpected withdrawals, beneficiary changes or PIN resets.
3. Freeze outbound money movement via the funding pause controls while
   investigating. In-flight withdrawals stay held until resolved.
4. Require step-up (PIN grant) before any sensitive change; verify the PIN
   was not reset through the takeover path.
5. Notify the user through the notifications feed if reachable.

## Kill switch (real trading)

- Global: set the trading switch to halted via the operator surface
  (`trading.trading_switches`). All new quotes and orders fail closed.
- Per-instrument: halt a single token when its market data is suspect or the
  issuer is under investigation. Existing open orders keep their state; the
  switch blocks new submissions only.
- In-flight orders continue through the gateway; fills still must equal the
  quote exactly or they wait in reconciliation.

## Restore from backup

1. Provision a clean Postgres instance.
2. `pg_restore --no-owner --no-privileges` the latest dump (verified working:
   see `docs/verification/addon-phase-17-evidence.md`).
3. Re-run the migrator only if the dump predates the current schema version;
   forward-only migrations apply cleanly on top.
4. Recreate the least-privilege `askvest_app` role grants (see
   `docs/deployment.md` section 3) before pointing the API at the restored DB.
5. Run `GET /health/ready`, then the reconciliation jobs, and confirm zero new
   findings before re-enabling traffic.

## Release checklist

- [ ] `dotnet build AskVest.slnx -c Release` clean, zero warnings.
- [ ] `dotnet test --solution AskVest.slnx` green (unit, architecture,
      integration; smoke when `ASKVEST_SMOKE_BASE_URL` is set).
- [ ] `dotnet list AskVest.slnx package --vulnerable --include-transitive` clean.
- [ ] New migrations reviewed: forward-only, no edits to applied migrations,
      safe on a live database (no long locks, no destructive changes).
- [ ] Migrator image built and run against a staging copy first.
- [ ] Env vars/secrets reviewed; no secrets in repo, images or logs.
- [ ] API docs (`docs/design`, OpenAPI) match actual behavior.
- [ ] Evidence script for changed surfaces re-run against the smoke stack.
- [ ] Rollback plan: previous image tag + migrator compatibility noted.
