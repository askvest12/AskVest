# Addon Phase 6 evidence: Practice Trading and Holdings

Branch `addon/phase-06-practice-trading`. Spec: `addon_verify_phase/06_Practice_Trading_and_Holdings.md`.
Raw HTTP transcript: `addon-phase-6-raw-http.log` (script `scripts/phase-6-practice-evidence.sh`).

## Step 1 verification (what already existed)

- Order model: `practice.practice_orders` + `practice_order_items`, states `open`/`filled`/`cancelled`; rejections are `Result` failures, not stored states. Placement and cancellation endpoints under `/api/v1/practice/orders`.
- Execution was inline inside `PracticeOrderService`; refactored behind `IPracticeExecutor` (`PracticeQuoteExecutor`) so Phase 12 real execution can implement the same seam. Fills post ledger journals inside the caller's transaction scope.
- Positions were balance-derived only. Added weighted-average cost basis via `PracticeCostBasis.Replay` over filled orders since the latest `practice.reset` event: `averageCost`, `costBasis`, `unrealizedGain`, `unrealizedGainPercent`, `realizedGain`, `sparkline` on each position item.
- Realized gain: sells now persist `realized_gain` on the order (`PracticeFillOutcome.RealizedGain`, migration `20261130230333_AddOrderRealizedGain`) and expose it on the order read.
- Order history filters: `state` (existing), plus `side`, `type`, `instrumentId`; invalid filter values answer `validation.failed` with field detail.
- Validation already covered: insufficient cash (`ledger.insufficient_funds`), oversell (`practice.insufficient_position`), unusable prices (`marketdata.unavailable` on halted/closed/unknown), min/max order amount, quantity rounding to zero, idempotency-key replay.
- Practice reset already cancels open orders, sweeps all balances to system accounts, re-grants credits, and writes the `practice.reset` event that scopes position replay; verified by `Reset_Sweeps_Cash_And_Practice_Assets_Back_To_System` and `Reset_Cancels_Open_Stops_And_Returns_Everything`.
- Cost basis method: weighted average cost, recorded in `docs/design/03-money-and-ledger-principles.md` (same method as the ledger-derived portfolio replay, so surfaces agree).

## Step 3 verification

Automated (all against real PostgreSQL via Testcontainers, plus the live stack):

- `Positions_And_Sells_Report_Cost_Basis_Realized_Gain_And_Filters` (new): buy, positions fields, partial sell with `realizedGain`, post-sell quantities, `side`/`instrumentId` filters, invalid `side` 400.
- `PracticeCostBasisTests` (new unit suite): replay math, partial sells, oversell inconsistency, rounding dust.
- Existing: `Fifty_Parallel_Buys_Of_100_Against_1000_Fill_Exactly_Ten` (cash never negative), `Parallel_Buys_Of_The_Full_Position_Never_Oversell` (units never negative), `Unusable_Prices_Are_Rejected` (halted/closed/unknown), `Idempotency_Key_Replay_Returns_First_Order_Without_A_Second_Fill`, `Practice_Never_Touches_The_Real_Book`, `Order_And_Ledger_Consistency_Holds_After_Mixed_Operations`, `Reconciliation_Is_Clean_After_Orders`, reset coverage.

Live HTTP (smoke stack, transcript in the raw log):

- Full journey: signup, verify, login, accept practice documents, set country NG, start practice account.
- Buy 100 USD of `sample-aapl` at 79.44: filled 1.258811 units, cashAmount 100.499946, fee 0.5. Same `Idempotency-Key` replay returned the identical order id with no second fill.
- Positions after buy: `averageCost` 79.8372, `costBasis` 100.499946, `unrealizedGain` -0.5, `unrealizedGainPercent` -0.497513, `realizedGain` "0", 40-point `sparkline`.
- Sell half (0.629405): filled, `realizedGain` -0.5. Hand check: removed cost = avg 79.8372 x 0.629405 = 50.250013; net proceeds = 49.749933 - 0.25 fee = 49.499933; realized = -0.500080 -> -0.5. Matches (fee drag on both legs).
- Positions after sell: quantity 0.629406, `costBasis` 50.250013, `realizedGain` -0.5, `unrealizedGain` -0.25; cash 9949.249987.
- Filters: `?side=sell` returns only sells, `?instrumentId=` scopes correctly, `?side=hold` -> 400 `validation.failed`, `?limit=1` pages.
- Oversell of 999999 units -> 422 `practice.insufficient_position`.

## Test totals

- Practice integration tests: 60 passed (includes the new lifecycle test).
- Practice unit tests: 41 passed.
- Architecture tests: 109 passed.
- Full solution build: 0 warnings.

## Honest gaps

- Order states are `open`/`filled`/`cancelled` with rejections returned as errors rather than a stored `rejected` state; this is the existing convention and keeps history clean. Spec allows "states kept small".
- `realized_gain` is computed at fill time from order replay; a historical correction path does not exist (none is required by the spec).
- Sparkline on positions comes from `IMarketData.GetSparklinesAsync`; with market data disabled the field is an empty list.
