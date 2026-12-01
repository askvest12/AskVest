# Phase 11 evidence: deposits and withdrawals

Raw transcript: `addon-phase-11-raw-http.log` (script `scripts/phase-11-funding-evidence.sh`, smoke stack, fake funding provider).

## Step 1 classification

| Item | Status | Evidence |
|---|---|---|
| Deposit initiation and confirmation flow | Verified Complete | `POST /real/funding/accounts` returns a provider instruction (`fpi-` reference); `POST /real/funding/deposit-intents` for intent rails; deposits list/get endpoints. Live: account created, reference `fpi-...`, idempotent replay returned the same account. |
| Webhook handling and statuses | Verified Complete | `POST /api/v1/webhooks/funding/{provider}` with HMAC-SHA256 signature + timestamp. Live: bad signature `401 webhook.invalid_signature`, stale timestamp `400 webhook.stale_timestamp`, unknown provider `404`. Deposit states `pending/credited/quarantined/failed/reversed/ignored`. |
| Ledger credited only after provider confirms | Verified Complete | `FundingDepositService.TryCreditAsync` posts the credit journal only on the provider's final completed state; shortfalls quarantine. Live: signed `completed` webhook produced one `credited` deposit and balance `ZAR available 500`; replaying the same `eventId` did not double-credit. |
| Withdrawal request flow, payout methods, holds, statuses | Verified Complete | Preview (`POST /real/funding/withdrawals/previews`) quotes fee (`feeAmount 2`, `totalDebited 102` on `receiveAmount 100`), hold journal placed at request, states `requested -> submitting -> submitted -> completed`. Live full lifecycle observed over HTTP. |
| Limits, fees, currency handling | Verified Complete | `Funding:Currencies`/`Pairs` config; `GET /real/funding/methods` returns per-currency deposit/withdrawal min/max/daily caps and fees. Live response shows ZAR and XOF limits. Over-limit preview refused with `funding.limit_exceeded` (`above_maximum`). |
| Identity verification and account gates | Verified Complete | All funding routes sit under `/real` (`RealEligible` policy). Live: brand-new verified user got `403 compliance.not_eligible` listing country/consent/kyc/learning blockers; after consents + country + KYC approval + required lesson, methods opened. |
| Idempotency and duplicate webhook protection | Verified Complete | `RequiresIdempotencyAttribute` on creates; `funding.webhook_events` dedupes by provider event id. Live: same `Idempotency-Key` on withdrawal placement returned the original withdrawal (`previewUsed: true`, same id); webhook replay credited once. |
| Reconciliation with provider records | Verified Complete | `FundingReservesService` compares provider settlement balances to ledger obligations and pauses withdrawals on repeated shortfall; `needs_reconciliation` withdrawal state preserves holds until a definitive provider answer; `FundingDepositJob`/`FundingPayoutProgressJob` poll providers for missed webhooks. |
| Payout method storage and masking | Verified Complete | Beneficiaries require a step-up grant bound to `currency:providerReference`; `maskedDisplay` only (`****moke ****6655 ****Bank` live). Cooling-off before first use (`cooling_off -> active` observed). |
| Activity feed | Verified Complete | Phase 8 feed shows `deposit` and `withdrawal` items with `completed` status live. |
| Practice mode | Verified Complete | No funding routes under `/practice`; live `GET /practice/funding/methods` and `POST /practice/funding/deposit-intents` both `404 route.not_found`. |

## Step 3 live verification summary

- Deposit: signed webhook -> `credited`, balance 500 ZAR; replay deduplicated; bad signature/stale timestamp/unknown provider all refused.
- Withdrawal: preview (fee quoted) -> step-up grant bound to `termsHash` -> placed `requested` -> `submitted` -> `completed`; balance `500 -> 398` (102 debited including fee), `held: 0`.
- Over-balance/over-limit preview refused (`funding.limit_exceeded`).
- Unverified second user refused on every real funding route (`compliance.not_eligible`).
- Idempotent replay of withdrawal placement returned the same withdrawal; no second hold.

## Tests

- `FundingApiTests`: 8/8 pass (real PostgreSQL, Testcontainers).
- `FundingSchemaTests`: 7/7 pass.
- `FundingSmokeTests` (existing): full deposit/convert/beneficiary/withdrawal journey plus webhook negatives and payout drills pass against this stack.
- Unit + architecture suites: see commit.

## Gaps found

None blocking. Notes: deposit "expired" is modeled as intent expiry plus terminal deposit states rather than a separate state; reconciliation is aggregate settlement-vs-ledger plus per-item `needs_reconciliation` holds, which matches the module's design.
