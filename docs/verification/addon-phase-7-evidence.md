# Phase 7 evidence: Portfolio Summary and Performance

Branch `addon/phase-07-portfolio-summary`. Raw HTTP log:
`addon-phase-7-raw-http.log` (script `scripts/phase-7-portfolio-evidence.sh`).
Live stack: `docker compose -f docker-compose.yml -f docker-compose.smoke.yml`
on `http://localhost:5081`, PostgreSQL 17, fake market data and KYC.

## Step 1 verification outcome

| Item | Before | Action |
|---|---|---|
| Summary endpoint per mode | Missing | Built `GET /api/v1/{practice,real}/portfolio/summary` |
| Definitions | Holdings endpoint had pieces, no card-level definitions | Defined and recorded in `docs/design/03-money-and-ledger-principles.md` ("Portfolio summary, performance and snapshots") |
| Deposits counted as returns | No change figure existed | Contribution-adjusted math via `PortfolioFlows.NetExternal` |
| Performance series | Missing | Built `GET .../portfolio/performance?range=` over snapshots + live point |
| Snapshot job | Missing | Built `portfolio.portfolio_snapshots` + `PortfolioSnapshotJob` (advisory lock, intraday upsert + eod once per day) |
| Empty state | Missing | `empty` flag, zero values, null gain figures, `no_previous_close` / `no_snapshot_history` flags |
| Practice isolation | N/A | Book-scoped queries; real route behind `RealEligible` (403 verified live) |
| Display currency | Phase 3 `DisplayFx` rates existed | Extracted `IDisplayFx` contract; summary/performance convert at read time |

## Definitions (as built and documented)

- Headline `balance` includes uninvested cash (`includesCash: true`); holdings
  value plus cash equals the headline because all three read the same replay.
- `totalInvested` = cost basis of currently held units; `currentValue` =
  market value; `unrealizedGain` = current - cost (+ percent of cost);
  `realizedGain` = gains locked in by sales. Deposits/withdrawals are never
  returns.
- `todayChange` = live total - latest `eod` snapshot before today - net
  external cash flow in the window. External = deposit, withdrawal,
  deposit_reversal, practice_credit_grant journals (and reversals of those),
  counting only `Portfolio:CashEquivalentAssets` rows so a deposit in a
  currency the book does not value cannot distort the figure (bug found and
  fixed during verification: the first cut counted all fiat/stablecoin).
- A practice reset inside the window suppresses the figure
  (`reset_in_window` / `reset_in_range` flags).

## Live verification (smoke stack, real HTTP)

- Empty account: `empty:true`, all zeros, `todayChange:null`,
  `unrealizedGainPercent:null`, flags `["no_previous_close"]`; performance
  `points:[]`, `empty:true`, `partialHistory:false`.
- After practice account (10000 grant): balance 10000, cashValue 10000,
  invested 0.
- Buy 100 USD of sample-aapl (fee 0.5): balance 9999.50 = cash 9899.50 +
  holdings 100.00; totalInvested 100.50; unrealizedGain -0.50 (-0.50%);
  realizedGain 0.
- `?currency=NGN` (rate 1600): balance 15999200.00, every money field
  converted; `?currency=GHS` on performance: 149992.50 (rate 15);
  `?currency=XXX` -> 400 `validation.failed`; `range=2y` -> 400.
- Partial sell 0.629485: order realizedGain -0.562633; summary realizedGain
  -0.56, totalInvested 50.25, unrealizedGain -0.31, cashValue 9949.19.
- Seeded yesterday `eod` snapshot (slot 2026-11-30, value 0) via psql to
  simulate a previous close: `todayChange.amount -0.63` then `-0.87` after
  the sell - only fee and price drift, the 10000 grant excluded.
- Snapshot job: `Portfolio__SnapshotIntervalMinutes=5` in smoke; three cycles
  produced 149 intraday rows; this user's rows at slots 00:45 and 00:55 with
  live cash/holdings split. `performance?range=1d` returned the two snapshot
  points plus the live point, `change.amount 0.06` (pure price drift),
  `partialHistory:true`, `historyFrom` set. `1w`/`all` returned the seeded eod
  point plus live point, `change.amount -0.77` = 9999.23 - 0 - 10000 grant.
- Real book isolation: practice-only user gets 403
  `compliance.not_eligible` on `/api/v1/real/portfolio/summary`.

## Tests

- `PortfolioFlowsTests`: 5 unit tests (external reasons, reversal-of-deposit
  cancellation, window bounds, non-cash-equivalent fiat exclusion, practice
  reset detection).
- `PortfolioSummaryTests`: 7 integration tests on real PostgreSQL -
  empty state, flow exclusion on today's change, buy cost-basis/fee drag,
  performance ranges with seeded eod history + bad range 400, snapshot job
  idempotent per slot, NGN conversion + unknown currency 400, practice/real
  book isolation with a real-eligible user and a direct ledger deposit.
- Full suites: 883 unit, 109 architecture, 21 portfolio integration - all
  green; solution builds with 0 warnings.

## Honest gaps

- EOD snapshot capture is verified by unit/integration tests and code path;
  live smoke ran before the configured 22:00 UTC hour so no live `eod` row
  was produced by the job (the seeded row exercised the read path).
- Load testing of summary/performance endpoints was not run; reads are
  single-user ledger replays bounded by `MaxJournalsPerReplay`, and the
  snapshot job iterated ~50 user-book pairs per cycle without incident.
- `partialHistory` for `all` compares earliest snapshot to first activity;
  seeded test data can mask it (noted above).
- Multi-currency cash outside `CashEquivalentAssets` is excluded from
  totals and flows consistently, matching the existing portfolio convention
  (non-USD fiat is displayed but not valued).
