# Phase 12 evidence: real trading

Scope: real-money buy and sell orders through the issuer gateway seam, gates,
consent requirements, kill switch and gateway reconciliation.

Raw HTTP log: `docs/verification/addon-phase-12-raw-http.log`
Script: `scripts/phase-12-trading-evidence.sh`
Stack: `docker-compose.yml` + `docker-compose.smoke.yml`, project `askvest-smoke`,
API on `localhost:5081`, fake issuer gateway routes `sample-gateway-evm-a/b`,
PostgreSQL 17. Smoke volume was reset before the run so gateway in-memory state
and ledger history agree.

## What already existed (verified, not rebuilt)

- Quote-bound orders: `POST /real/quotes` returns a firm quote with `termsHash`;
  `POST /real/orders` requires a PIN step-up grant bound to that hash
  (`auth.step_up_invalid` on mismatch, covered by tests).
- Holds: cash hold at order placement, release on failure/cancel, settle on
  exact-fill; `needs_reconciliation` keeps holds on uncertainty.
- Async lifecycle: `pending_submission -> submitting -> submitted -> executed`,
  plus `failed`, `cancelled`, `needs_reconciliation`; `TradingProgressJob` polls
  gateway status; `FakeIssuerGateway` scenarios cover rejection, delayed fill,
  submit timeout and fill mismatch.
- Idempotent order placement: replaying the same `Idempotency-Key` returns the
  original order (verified live: identical order id returned twice).
- Realized gain and holdings reuse the Phase 6/7 replay path.

## Built in this phase

- `ITradingOperator` contract (`Contracts/ITradingOperator.cs`) with
  `TradingOperatorService`: engage/release/list kill switches and read
  reconciliation findings. Not reachable over HTTP by design.
- `trading.trading_switches` table + runtime checks in `QuoteService` and
  `OrderService` (`EngagedReasonAsync`): global switch (null instrument id)
  halts everything; per-instrument switch halts one instrument. Quotes and
  orders are refused before any hold is posted; reads are unaffected.
- `IIssuerGateway.GetPositionsSnapshotAsync` + `GatewayPositionsSnapshot`
  records; `FakeIssuerGateway` implements it from its fill ledger.
- `TradingReconciliationService` + `TradingReconciliationJob`
  (`Trading:ReconciliationIntervalMinutes`, default 60, smoke 1): compares
  gateway aggregate positions and settlement cash against executed-order deltas
  and ledger asset totals; writes `trading.reconciliation_findings` rows
  (kind `position`/`cash`) without auto-correcting; dedupes identical findings
  for 24h; advisory-locked single runner.
- Phase 10 consent wiring in `OrderService.PlaceAsync`: buys on tokenized
  instruments require `token_disclosure` and `issuer_terms:{issuerId}` via
  `IConsentGuard.EnsureAcceptedAsync`; unconfigured or superseded documents
  fail closed with `compliance.not_eligible`.
- Migration `20261201055235_AddTradingSwitchesAndFindings` (tables
  `trading.trading_switches`, `trading.reconciliation_findings`).

## Live HTTP verification (smoke stack)

| Check | Result |
|---|---|
| Catalog instrument detail shows `disclosure.tokenized: true` and `issuerTermsUrl` | 200, fields present |
| Buy quote without `issuer_terms` consent | quote 200; order POST 403 `compliance.not_eligible` naming `issuer_terms:sample-issuer-north` |
| After accepting issuer terms | buy quote 200, order `executed` (gateway ref `fake-order-...`), balances show `SMPHFX1` qty and USD debited exactly |
| Order replay with same idempotency key | same order id returned, no second order |
| Sell `sellAll` | quote + order `executed`; token balance back to 0, USD restored minus spread |
| Global kill switch (DB row via operator path) | new quote 422 `trading.not_available` / `trading_disabled`; `GET /real/balances` and `GET /real/orders/{id}` still 200; after release, quote 200 again |
| Per-instrument kill switch | quote 422 `instrument_disabled`; released after check |
| Kill switch audit | `trading.trading_switches` rows show engaged/released timestamps |
| Reconciliation job | ran on 1-minute cycle; `trading.reconciliation_findings` empty after buy+sell lifecycle (zero unexplained discrepancies) |
| Email-unverified user | login refused `auth.email_not_verified` |
| Email-verified, KYC-pending user | `POST /real/quotes` 403 `compliance.not_eligible` listing country/consent/KYC/learning blockers |

## Automated tests

- `TradingApiTests`: 8/8 pass, including new coverage:
  - `Kill_Switch_Refuses_New_Quotes_While_Reads_Still_Work` (global switch via
    `ITradingOperator`, quote refused, balances still served, release restores)
  - `Instrument_Kill_Switch_Only_Halts_That_Instrument`
  - `Tokenized_Buy_Requires_Issuer_Terms_Consent` (order refused
    `compliance.not_eligible` without the purchase-scoped document)
  - Existing lifecycle, rejection hold release, fill-mismatch
    `needs_reconciliation`, step-up binding and limits tests all still pass.
- Fixture change: `issuer_terms:issuer-trading` configured as a
  `RequiredFor: "purchase"` document and accepted by real-ready users;
  `ComplianceTestUsers.TermsHash` made `internal` for reuse.
- Unit and architecture suites: see commit; full `dotnet test` layers green.

## Honest gaps

- The blocking decision (real broker/custody partner) is unresolved: the only
  execution adapter is the deterministic fake, which is refused in Production
  by configuration rules. Everything behind `IIssuerGateway` is adapter-shaped
  and ready for a real implementation.
- `ITradingOperator` has no HTTP surface; operators flip switches through the
  contract (service/DB tooling). Live evidence engaged switches by inserting
  `trading.trading_switches` rows directly, equivalent to what the contract
  writes.
- Reconciliation compares aggregate gateway state; per-user attribution of a
  discrepancy is out of scope (findings carry asset-level deltas only).
- The fake gateway keeps order state in memory; a restart loses it and the
  next reconciliation cycle will (correctly) report discrepancies for orders
  executed before the restart. A real adapter is expected to answer
  `GetPositionsSnapshotAsync` durably.
