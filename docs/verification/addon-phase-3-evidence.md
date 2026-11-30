# Phase 3 evidence: Accounts and Ledger

Branch: `addon/phase-03-accounts-ledger`. Verified against the smoke stack
(`docker-compose.yml` + `docker-compose.smoke.yml`, API on 127.0.0.1:5081)
and the integration suite (real PostgreSQL via Testcontainers).

## Step 1 verification results

| Item | Status | Evidence |
|---|---|---|
| Real + practice accounts per user, exactly once | Verified | Ledger user accounts per book (`user_available`, `user_held`) created lazily inside the posting transaction; `Twenty_Parallel_First_Uses_Create_One_User_Account` fires 20 parallel first posts and asserts one account. Eligibility for money movement is enforced by `PracticeEligible`/`RealEligible` policies on `/practice` and `/real` route groups, not account status, so there is no separate "inactive" flag to drift. |
| Double-entry ledger, immutable, idempotent | Verified | Every journal must sum to zero (deferred DB trigger re-checks at commit); journals and entries are append-only; idempotency keys `module:operation:id` with `ON CONFLICT` tolerance; mismatched replay returns `ledger.idempotency_conflict` (409). `Fifty_Parallel_Identical_Posts_Create_One_Journal` proves replay safety under concurrency. |
| Balances derived, never edited | Verified | `account_balances` rows are updated only inside the posting transaction under row locks in account-id order; no update path outside `ILedger.PostJournalAsync` exists (architecture tests enforce module boundaries). |
| Currency model | Partial -> fixed | Real book settles USD fiat and token assets; practice book uses `P.` prefixed assets and credits. Display conversion had no rate source; added `DisplayFx` config + `GET /api/v1/fx/rates` (see below). Profile `BaseCurrency` (Phase 2) carries the display preference. |
| Practice starting credits and reset | Verified | `Practice:StartingCredits` (default 10000), `practice_credit_grant` journal reason, `practice_reset` closes every non-zero practice balance back to system accounts then re-grants; cooldown and per-window limits enforced. `PracticeSmokeTests.Practice_Journey_Account_Orders_Stops_Reset_And_Isolation` passes over real HTTP. |
| USD price to credits rule | Partial -> fixed | Implicit 1:1 with no named constant. Added `Practice:CreditsPerUsd` (decimal, default 1, validated positive) applied in `PracticeOrderMath.ComputeBuy/ComputeSell`; documented in `03-money-and-ledger-principles.md`. |
| Negative balance and concurrent double spend | Verified | Balance check inside the posting transaction with locked rows; `Hundred_Parallel_Debits_Of_Ten_Against_500_Succeed_Exactly_Fifty_Times` and `Twenty_Parallel_First_Uses...` prove no overspend; user-kind accounts can never go negative. |
| Real/practice separation | Verified | Separate books (`Book.Real`/`Book.Practice`), separate account id spaces, `P.` asset prefix reserved (catalog importer rejects real `P.` codes), smoke journey asserts cross-book isolation. |
| Reconciliation routine | Verified | `LedgerReconciliationService` hosted job compares journal sums and cached balances vs entry sums; ran in the smoke stack: `Ledger reconciliation completed with zero mismatches.` |

## Step 2 additions

- `src/Modules/AskVest.Modules.Ledger/Configuration/DisplayFxOptions.cs`:
  `DisplayFx:Rates` dictionary keyed `FROM_TO` (for example `USD_NGN`).
- `src/Modules/AskVest.Modules.Ledger/Services/DisplayFxService.cs`: returns
  configured pairs plus identity rate 1 for every currency seen; malformed
  keys and non-positive rates are skipped.
- `GET /api/v1/fx/rates` in `LedgerEndpoints.Map`: authenticated, read-only,
  returns `{ from, to, rate }` with money-safe string decimals.
- `Practice:CreditsPerUsd` option (default 1) wired through
  `PracticeOrderMath` and all three call sites in `PracticeOrderService`.
- Config: `"DisplayFx": { "Rates": {} }` in `appsettings.json`;
  `DisplayFx__Rates__USD_NGN=1600`, `DisplayFx__Rates__USD_GHS=15` in
  `docker-compose.smoke.yml`.
- Docs: `docs/design/03-money-and-ledger-principles.md` gained a "Display FX
  rates" section and the `CreditsPerUsd` rule.

## Step 3 test evidence

- `LedgerSmokeTests.Ledger_Journey_Practice_Real_Separation_And_Isolation`:
  PASS over real HTTP (smoke stack).
- `PracticeSmokeTests.Practice_Journey_Account_Orders_Stops_Reset_And_Isolation`:
  PASS over real HTTP (smoke stack).
- `DisplayFxApiTests` (2 new integration tests, real PostgreSQL): configured
  pairs returned, identities synthesized, malformed keys dropped,
  unauthenticated -> 401 `auth.unauthenticated`. PASS.
- `LedgerPostingTests`: all concurrency, idempotency, unbalanced-rejection and
  first-use tests PASS.
- `PracticeOrderMathTests`: existing cases updated for the new parameter plus
  2 new cases proving `CreditsPerUsd != 1` scales buy cost and sell proceeds.
  36 practice unit tests PASS.
- `PracticeOrderTests` + `LedgerPostingTests` integration run: PASS.
- Solution build: 0 warnings, 0 errors.

## Live HTTP evidence (smoke stack)

`GET /api/v1/fx/rates` with a freshly signed-up, verified, logged-in user:

```json
"data": [
  { "from": "USD", "to": "GHS", "rate": "15" },
  { "from": "USD", "to": "NGN", "rate": "1600" },
  { "from": "GHS", "to": "GHS", "rate": "1" },
  { "from": "NGN", "to": "NGN", "rate": "1" },
  { "from": "USD", "to": "USD", "rate": "1" }
]
```

Unauthenticated call -> 401 `auth.unauthenticated` envelope.

## Honest gaps

- Accounts are created lazily on first ledger touch rather than at signup.
  Exactly-once is proven under 20-way concurrency and eligibility policies
  gate every money route, so the observable contract matches the spec; the
  home card "account is ready" state is a Phase 7/9 concern.
- Display FX rates are static configuration, not a live provider feed. That
  matches the spec ("provider-backed or configured"); a provider-backed table
  can replace the config source later without API changes.
- The smoke stack image predates the `CreditsPerUsd` change; default 1 keeps
  behavior identical and the math is covered by unit + integration tests.
