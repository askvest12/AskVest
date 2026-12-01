# Phase 8 evidence: Activity feed

Spec: `addon_verify_phase/08_Activity_Feed.md`. Branch:
`addon/phase-08-activity-feed`. Raw HTTP log:
`docs/verification/addon-phase-8-raw-http.log` (30 requests against the
running smoke stack, `docker-compose.yml` + `docker-compose.smoke.yml`,
API on :5081).

## What exists

- `GET /api/v1/{practice|real}/activity` - unified newest-first feed with
  `type`, `limit` and `cursor` parameters, one uniform item shape.
- `GET /api/v1/{practice|real}/activity/{feedId}` - item detail plus a
  source-specific `related` payload.
- Read model only: Portfolio `ActivityService` k-way merges three
  keyset-paged contract streams (`ILedger.GetActivityJournalsAsync`,
  `IPractice.GetOrderActivityPageAsync`, `IFundingActivity.ListActivityAsync`)
  behind a per-source position cursor. No new tables, no money facts stored.
- Sources by book: journals + orders for practice; journals + orders +
  funding (deposits, deposit intents, withdrawals, conversions) for real.

## Step 1 verification (before building)

No activity feed existed anywhere in the codebase. `IPractice.GetOrdersSinceAsync`
existed as a contract stub whose doc comment already named Phase 8 as the
consumer; the ledger had `GetMovementsAsync` (movement rows, not journal
items); funding had no read contract at all. Every source query, filter
mapping, cursor codec and detail resolver was new code.

## Live verification (smoke stack)

- Empty feed before the practice account: `200` with `items: []`,
  `nextCursor: null`, `hasMore: false`.
- After account grant + two buys: merged feed returns three items newest
  first - `order:` trade (Buy SAPL, 50.249933 USD), `order:` trade (Buy
  SAPL, 100.499946 USD), `journal:` practice_credit (10000 USD). Uniform
  shape confirmed on every row: `id`, `type`, `status`, `at`, `title`,
  `amount` (decimal string), `currency`, `instrumentId`, `symbol`, `side`,
  `referenceId`.
- `type=trade` returns only the two trades; `type=practice_credit` returns
  only the grant; `type=deposit` returns empty on the practice book.
- `type=bogus` -> `400 validation.failed`; `cursor=!!!bad!!!` ->
  `400 validation.failed` ("The cursor is invalid.").
- `limit=2` page 1 returns two items with a non-null `nextCursor`
  (base64 JSON carrying per-source positions) and `hasMore: true`; page 2
  returns the remaining grant with `nextCursor: null`, `hasMore: false`.
  No skips, no repeats across the source boundary.
- `GET .../activity/order:{id}` -> `200` with `item` plus `related`
  order detail (`state`, `filledQuantity`, `fillPrice`, `cashAmount`,
  `fee`, timestamps) - all money fields as strings.
- `GET .../activity/order:{random-guid}` and
  `GET .../activity/not-a-feed-id` -> `404 resource.not_found`.
- After a market sell: `type=trade` shows three trades newest-first with
  correct `side` (sell/buy/buy) and amounts.
- `GET /api/v1/real/activity` for a practice-only user -> `403
  compliance.not_eligible` with the standard blocker details; eligibility
  policies apply because the endpoints sit inside `MapBookPortfolio`.

## Automated tests

- `tests/AskVest.IntegrationTests/Portfolio/ActivityFeedTests.cs`: 6 tests,
  all passing (practice feed merge order, type filters, invalid
  filter/cursor rejection, detail endpoint, real feed including funding
  items).
- Unit: 883 passed. Architecture: 110 passed (Portfolio boundary
  allow-list updated for the new `AskVest.Modules.Funding` reference,
  which is a contracts-only dependency).
- Full `dotnet build`: zero warnings.

## Bugs found and fixed during the phase

- `FundingKinds(null)` returned `null` ("all kinds") but the funding-source
  guard skipped funding entirely on unfiltered real feeds - fixed to skip
  only when the filter resolves to an empty set.
- Money and quantity fields inside `related` payloads serialized as JSON
  numbers - fixed via invariant-culture string helpers; verified live.
- Interpolated SQL in `LedgerService.GetActivityJournalsAsync` tripped
  CA2100 - rewritten as a plain verbatim string with a boolean parameter.
- Nullable `Guid` conditional needed an explicit `(Guid?)null` cast
  (CS0173); `string.CompareOrdinal` does not translate to SQL so ordering
  uses `(posted_at, journal_id)` keyset directly.

## Honest gaps

- Funding items on the real feed are covered by the integration test
  (deposit row seeded directly) but not by a live smoke journey: creating
  a real deposit intent requires real-book eligibility (KYC + consents +
  learning), which the smoke user does not complete. The funding SQL union
  and status normalization are exercised by integration tests against real
  PostgreSQL.
- Practice `pending`/`failed` order states appear in the feed only if such
  orders exist; the smoke provider fills immediately, so live evidence shows
  `completed` items only. Status mapping is covered by integration tests.
- Practice reset appears as a `practice_credit`-adjacent journal item via
  the reason-code mapping; a dedicated reset label was not added.
