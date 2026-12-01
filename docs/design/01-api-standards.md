# 01. API Standards

## Response envelope

Every response, including framework errors, uses this shape. `success`, `message`, `data`, `error` are the contract fields; `correlationId` is added for support tracing.

```json
{
  "success": true,
  "message": "Service information retrieved.",
  "data": { },
  "error": null,
  "correlationId": "0194f0a8c3b07c4e9a1d5e2b7f6c3a10"
}
```

```json
{
  "success": false,
  "message": "The request is not valid.",
  "data": null,
  "error": {
    "code": "validation.failed",
    "details": [ { "field": "amount", "message": "Amount must be greater than zero." } ]
  },
  "correlationId": "0194f0a8c3b07c4e9a1d5e2b7f6c3a11"
}
```

`message` is human readable and safe to show. Clients branch on `error.code`, never on `message`. No 204 responses: success with nothing to return is 200 with `data: null`.

## Error code catalogue

Pattern `^[a-z]+(_[a-z]+)*(\.[a-z]+(_[a-z]+)*)+$`.

| Code | HTTP | Meaning |
|---|---|---|
| `validation.failed` | 400 | Request failed validation; `details` lists fields |
| `request.malformed` | 400 | Body is not valid JSON or not readable |
| `request.too_large` | 413 | Body exceeds the size limit |
| `request.unsupported_media_type` | 415 | Content type is not supported |
| `request.timeout` | 504 | Request exceeded the time limit |
| `route.not_found` | 404 | No route matched |
| `route.method_not_allowed` | 405 | Route exists, method does not |
| `resource.not_found` | 404 | Resource does not exist or is not visible |
| `resource.conflict` | 409 | State conflict (for example unique violation) |
| `business.rule_violated` | 422 | Domain rule rejected the command |
| `auth.unauthenticated` | 401 | No valid credentials (Phase 1) |
| `auth.forbidden` | 403 | Authenticated but not allowed (Phase 1) |
| `auth.invalid_credentials` | 401 | Wrong email or password, or unknown email (identical) |
| `auth.email_not_verified` | 403 | Password correct, email not yet verified |
| `auth.account_disabled` | 403 | Account disabled |
| `auth.account_pending_deletion` | 403 | Deletion cooling-off in progress |
| `auth.invalid_code` | 400 | One-time code wrong, expired, consumed or exhausted |
| `auth.token_expired` | 401 | Access token past its lifetime |
| `auth.session_revoked` | 401 | Session revoked or expired |
| `auth.refresh_invalid` | 401 | Refresh token unknown, expired, rotated (theft) or session dead |
| `auth.refresh_conflict` | 409 | Rotated refresh token replayed inside grace window |
| `auth.pin_not_set` | 422 | No PIN configured for this account |
| `auth.pin_invalid` | 422 | PIN wrong |
| `auth.pin_locked` | 429 | PIN locked, `Retry-After` set |
| `auth.step_up_invalid` | 403 | Step-up grant missing, expired, consumed, wrong purpose, session or binding |
| `account.deletion_blocked` | 422 | A registered blocker prevents deletion, reasons in details |
| `compliance.not_eligible` | 403 | Practice or Real gate failed; one detail per blocker reason code |
| `compliance.consent_version_mismatch` | 409 | Consent request does not match current document versions |
| `compliance.kyc_attempts_exhausted` | 409 | KYC attempt limit reached |
| `compliance.identity_verification_required` | 403 | Real-money action attempted while identity verification is not approved; the app routes the user to the verify step |
| `webhook.invalid_signature` | 401 | Webhook signature verification failed |
| `webhook.stale_timestamp` | 400 | Webhook timestamp missing or outside tolerance |
| `ledger.unbalanced` | 422 | Journal entries do not sum to zero per asset |
| `ledger.insufficient_funds` | 422 | Debit would take a user-kind balance negative |
| `ledger.amount_invalid` | 422 | Zero amount, too many fractional digits for the asset scale, or too many integer digits |
| `ledger.asset_unknown` | 422 | Asset code is not registered |
| `ledger.book_mismatch` | 422 | Lines span books or an account belongs to another book |
| `ledger.idempotency_conflict` | 409 | Same idempotency key, different journal content |
| `ledger.already_reversed` | 409 | Journal already has a reversal |
| `catalog.address_invalid` | 422 | Address fails the chain family's validation or canonicalization |
| `marketdata.unavailable` | 503 | Market data provider failed and no cached data exists; fail closed |
| `practice.account_not_started` | 409 | Practice account does not exist yet; call `POST /practice/account` first |
| `practice.market_unavailable` | 422 | Latest price is not usable for execution; details carry the label and session |
| `practice.instrument_unavailable` | 422 | Instrument is missing, inactive, delisted, non-USD or has no valid practice asset |
| `practice.insufficient_position` | 422 | Sell quantity exceeds the available practice position |
| `practice.order_invalid` | 422 | Order fails validation; details name the reason (too small, too large, stop not below market, too many open stops, quantity rounds to zero) |
| `practice.reset_not_allowed` | 422 | Reset refused by the cooldown or the rolling 30 day limit |
| `learning.quiz_required` | 422 | Lesson has a quiz; complete it through `quiz-attempts` instead |
| `portfolio.watchlist_full` | 422 | Watchlist is at its maximum size |
| `assistant.unavailable` | 503 | Assistant disabled, provider error, timeout or malformed model output after retry; fail closed |
| `assistant.budget_exceeded` | 429 | The caller's rolling 24-hour assistant token budget is spent; Retry-After is set |
| `trading.not_available` | 422 | Quote refused; details list the catalog blocker codes or the closed-market reason |
| `trading.order_invalid` | 422 | Order fails validation; details name the reason (below minimum, above maximum, daily limit, too many open orders, quantity scale) |
| `trading.quote_unavailable` | 503 | Gateway failure or the price deviation guard refused the quote |
| `trading.quote_invalid` | 409 | Quote expired, already used or not found; the client must request a new quote |
| `wallet.not_available` | 422 | Wallet operation refused; details name the reason (token not withdrawable, chain disabled, paused, no usable price, cooling off handled separately) |
| `wallet.address_invalid` | 422 | Address fails validation, is internal or a deposit address, fails screening, or the address book is full |
| `wallet.address_cooling_off` | 422 | Address exists but is still cooling off; details carry the active-from time |
| `wallet.limit_exceeded` | 422 | Withdrawal fails a limit; details name the limit (minimum, maximum value, rolling 24 hour value) |
| `wallet.preview_invalid` | 409 | Preview expired, already used or unknown; request a new preview |
| `wallet.unavailable` | 503 | Custody or screening provider failure; fail closed |
| `funding.not_available` | 422 | Funding operation refused; details name the reason (currency or method unsupported for the country, pair disabled, paused, restricted) |
| `funding.limit_exceeded` | 422 | Funding operation fails a limit; details name the limit (minimum, maximum, rolling caps, fresh-deposit lock) |
| `funding.beneficiary_invalid` | 422 | Beneficiary fails validation; details name the reason (bad details, name mismatch, book full) |
| `funding.beneficiary_cooling_off` | 422 | Beneficiary exists but is still cooling off; details carry the active-from time |
| `funding.quote_invalid` | 409 | Conversion quote or withdrawal preview expired, used or unknown; the client must request a new one |
| `funding.quote_unavailable` | 503 | FX provider failure, stale rate or out-of-band jump; fail closed |
| `funding.unavailable` | 503 | Funding provider failure; fail closed |
| `gift.recipient_not_found` | 400 | No active account owns the recipient email, or the sender tried to gift themselves |
| `gift.limit_exceeded` | 429 | A gift limit was exceeded (pending outgoing, per-day sent or received, amount cap) |
| `gift.claim_invalid` | 403 | Claim code unknown, or the gift is not addressed to the caller's verified email |
| `gift.claim_locked` | 429 | Too many failed claim attempts on the gift |
| `gift.not_claimable` | 409 | Gift is claimed, cancelled or expired; only the sender may cancel a pending gift |
| `idempotency.key_missing` | 400 | State-changing call without `Idempotency-Key` |
| `idempotency.key_invalid` | 400 | Key fails the format rule |
| `idempotency.key_reused` | 422 | Same key, different request fingerprint |
| `idempotency.request_in_progress` | 409 | Same key is being processed; retry later |
| `idempotency.replay_unavailable` | 409 | Stored response had no body; read the resource |
| `rate_limit.exceeded` | 429 | Too many requests; see `Retry-After` |
| `service.unavailable` | 503 | Dependency unavailable, fail closed |
| `server.unexpected` | 500 | Unhandled error; generic message only |

## Versioning

Version in the path (`/api/v1`). No version library. Breaking changes require `/api/v2`.

## JSON rules

- camelCase property names.
- Enums serialize as strings.
- `decimal` serializes as strings; a JSON number for a decimal field is rejected.
- Display figures are rounded half up to the configured decimals (2 by default); quantities and prices are returned exactly and nothing else rounds silently.
- Timestamps are ISO 8601 UTC with `Z`.
- Unknown request properties are rejected (`UnmappedMemberHandling.Disallow`).
- Duplicate JSON properties are rejected.
- Request body limit: 1 MB.

## Authentication

Bearer JWT (ES256) in the `Authorization` header. Missing or invalid credentials return the standard 401 envelope with `WWW-Authenticate: Bearer`. Tokens in query strings are never accepted. Authenticated endpoints resolve the session by primary key on every request; revocation is immediate.

## Market data responses

Prices, volumes and candle values serialize as JSON strings, never numbers, and are never rounded silently. Every price item carries `source`, `asOf`, `ageSeconds`, `session`, `label`, `usableForExecution` and `previousClose`. The label vocabulary is fixed: `live`, `delayed`, `closed`, `halted`, `stale`, `unavailable`. `usableForExecution` is true only for `live` or `delayed` in a `regular` session; consumers must never execute on `stale`, `halted` or `unavailable`, and latest-price request handlers never call the provider (only the poller does).

## Pagination

Cursor based. `limit` defaults to 20, maximum 100. Page shape:

```json
{ "items": [], "page": { "nextCursor": null, "hasMore": false, "limit": 20 } }
```

Cursors are opaque to clients (base64url payloads, see `CursorCodec` in SharedKernel).

## Idempotency contract

Header `Idempotency-Key` (8 to 128 chars of `[A-Za-z0-9_.:-]`). Opt in with `.RequireIdempotency()`, opt out with `.ExemptFromIdempotency("reason")`. Full algorithm in Step 8 of the phase plan and ADR 0005. Replays return `Idempotency-Replayed: true`.

## Rate limit contract

429 with `error.code = rate_limit.exceeded` and a `Retry-After` header in seconds.

## Headers

- `X-Correlation-Id`: accepted inbound only if it matches `^[A-Za-z0-9._-]{8,64}$`, echoed outbound always.
- `Idempotency-Key`: inbound on state-changing endpoints.
- `Idempotency-Replayed: true`: outbound on replays.

## Trading endpoints

All under `/api/v1/real` behind the `RealEligible` policy. `POST /quotes`, `POST /orders` and `POST /orders/{orderId}/cancel` require an `Idempotency-Key`; `GET /quotes/{quoteId}`, `GET /orders` and `GET /orders/{orderId}` are reads. Quote and order money fields serialize as strings; the gateway key and gateway reference never appear in any response. Order states are `pending_submission`, `submitting`, `submitted`, `executed`, `failed`, `cancelled` and `needs_reconciliation`; clients must treat `needs_reconciliation` as "funds still held, outcome pending" and never as an error to retry blindly.

## Wallet endpoints

All under `/api/v1/real` behind the `RealEligible` policy. `POST /wallets`, `POST /withdrawal-addresses`, `POST /withdrawals/previews`, `POST /withdrawals` and `POST /withdrawals/{withdrawalId}/cancel` require an `Idempotency-Key`; `DELETE /withdrawal-addresses/{addressId}` is exempt as naturally idempotent (removing twice is harmless). Quantities, fees and amounts serialize as strings; provider keys, provider references, custody addresses of other users and grant tokens never appear in any response. Withdrawal states are `previewed`, `requested`, `submitting`, `submitted`, `completed`, `failed`, `cancelled` and `needs_reconciliation`; deposit states are `pending`, `credited`, `quarantined` and `ignored`. Clients must treat `needs_reconciliation` as "funds still held, outcome pending".

## Funding endpoints

All under `/api/v1/real` behind the `RealEligible` policy except `POST /webhooks/funding/{provider}`, which is anonymous and authenticates by signature. `POST /funding/accounts`, `POST /funding/deposit-intents`, `POST /funding/conversions/quotes`, `POST /funding/conversions`, `POST /funding/beneficiaries`, `POST /funding/withdrawals/previews`, `POST /funding/withdrawals` and `POST /funding/withdrawals/{withdrawalId}/cancel` require an `Idempotency-Key`; `GET /funding/deposit-intents` and `GET /funding/deposit-intents/{intentId}` expose intent-based deposit rails where the provider issues one-time payment details per exact amount; `DELETE /funding/beneficiaries/{beneficiaryId}` and the webhook are exempt (naturally idempotent and own deduplication respectively, reasons on the endpoints). Amounts, fees, rates and limits serialize as strings; beneficiary bank or mobile money details are accepted in request bodies only and never appear in any response, log, database row or idempotency record; provider references never appear in any response. Deposit states are `pending`, `credited`, `quarantined`, `failed`, `reversed` and `ignored`; conversion states are `quoted`, `completed` and `expired`; beneficiary states are `cooling_off`, `active` and `removed`; cash withdrawal states are `previewed`, `requested`, `under_review`, `submitting`, `submitted`, `completed`, `failed`, `cancelled` and `needs_reconciliation`. Clients must treat `needs_reconciliation` as "funds still held, outcome pending".

## Assistant endpoints

All under `/api/v1/assistant` and behind the `Assistant` policy, which requires practice eligibility plus acceptance of the `ai_processing` consent document; a missing consent answers 403 `compliance.not_eligible` naming `ai_processing`. `POST /messages` requires an `Idempotency-Key` so a retry never repeats a model call; the platform idempotency store briefly holds the response body (citations, fact cards, actions) for its retention window, the same as any other response. `GET /conversations`, `GET /conversations/{id}` and `DELETE /conversations/{id}` are naturally read or idempotent operations; delete is exempt with its reason on the endpoint. `POST /api/v1/diagnostics/assistant-scenario` is a probe: it exists only when the Phase 0 probe flag is on, never in Production, and does nothing unless the configured model is the deterministic fake. Content policy failures are not errors: they return 200 with the safe message and `policy.blocked` true.

## OpenAPI and Scalar

Every endpoint documents success type `ApiResponse<T>` and the standard error statuses. Idempotent endpoints document the `Idempotency-Key` header via `.WithStandardErrors()`. Docs are configuration-gated and off in Production.
