# Phase 9 evidence: Onboarding checklist and identity verification

Spec: `addon_verify_phase/09_Onboarding_Checklist_and_Identity_Verification.md`.
Branch: `addon/phase-09-onboarding-verify`. Raw HTTP log:
`docs/verification/addon-phase-9-raw-http.log` against the running smoke
stack (API :5081, Mailpit :18025).

## Blocking decisions (user asleep, decided and documented)

- Provider: `FakeKycProvider` already ships behind `IKycProvider` with
  HMAC-SHA256 signed webhooks; production guard refuses the fake outside
  Development/Test when real-money countries are configured. No new
  provider needed.
- Checklist steps: `create_account`, `verify_identity`, `add_money`,
  `first_investment`. Derived entirely from real state; `add_money` locks
  until verification is approved (deposits require Real eligibility) and
  `first_investment` accepts a trade in either book per the spec's
  "real or practice" wording.

## Step 1 verification (before building)

Already complete and re-verified: provider boundary, session
start/resume, attempt limit (3), signed webhook with timestamp tolerance
and event-id dedupe, approval screening, rejection codes, eligibility
blockers, `RealEligible` route policy. Missing: a status read for the
app, a service-level real-money guard for Phases 11/12/15, and the
checklist itself.

## What was built

- `IRealMoneyGuard` (Compliance.Contracts): `GetVerificationStateAsync`
  and `EnsureIdentityVerifiedAsync`, implemented by `RealMoneyGuard`.
  Status is derived (`not_started`, `in_review`, `approved`, `rejected`,
  `expired`); only a live approval passes. Failure code:
  `compliance.identity_verification_required` with a `kyc_status` detail.
- `GET /api/v1/compliance/kyc/status`: status, rejectionCode,
  attemptsUsed/Remaining, decidedAt, expiresAt. No personal data.
- `GET /api/v1/onboarding/checklist` (Portfolio): four steps with
  done/pending/locked, completed/total counts, estimatedMinutes on the
  verify step. Reads `IRealMoneyGuard`, `IFundingActivity` (new
  `HasCreditedDepositAsync`) and `ILedger` trade journals.
- Error code documented in `docs/design/01-api-standards.md`;
  `docs/design/compliance.md` contracts section updated.

## Live verification (smoke stack)

- New user: checklist `completed: 1, total: 4`; `create_account` done,
  `verify_identity` pending (estimatedMinutes 2), `add_money` locked,
  `first_investment` pending. `kyc/status` = `not_started`,
  attemptsRemaining 3.
- `POST /kyc/start` before consents/country: `403 compliance.not_eligible`.
- After all documents + NG: checklist still 1/4.
- `kyc/start`: sessionUrl + providerReference, status `in_review`,
  attemptsUsed 1 / remaining 2.
- Webhook with wrong signature: `401 webhook.invalid_signature`; stale
  timestamp: `400 webhook.stale_timestamp`; correctly signed approval:
  `200`; identical replay: `200` deduplicated.
- `kyc/status` = `approved` with decidedAt/expiresAt (+24 months).
  Checklist = 2/4, `add_money` now pending.
- `/real/activity` still `403 compliance.not_eligible` with
  `learning_required`: KYC approval alone does not open Real.
- Practice buy: checklist = 3/4, `first_investment` done.
- Credited `funding.deposits` row seeded directly (the provider deposit
  path is Phase 11 scope and already covered by `FundingSmokeTests`):
  checklist = 4/4, `add_money` done.

## Automated tests

- `tests/AskVest.IntegrationTests/Portfolio/OnboardingChecklistTests.cs`:
  4 tests, all passing - fresh-state derivation plus guard failure,
  approve -> deposit -> invest journey to 4/4, rejection with reason
  code, expired approval flipping status and failing the guard.
- Existing `KycAndWebhookTests` and `ComplianceSmokeTests` already cover
  signature, replay, stale timestamp, attempt exhaustion and blocked
  countries; `FundingSmokeTests` covers the real deposit credit path.
- Unit: 883 passed (one unrelated timing flake in
  `PasswordHasherTests` under docker build load, green on rerun).
  Architecture: 110 passed.

## Honest gaps

- `compliance.identity_verification_required` is not reachable over HTTP
  yet: no Phase 11/12/15 endpoint exists to call the guard. It is proven
  by integration tests resolving `IRealMoneyGuard` from DI.
- The live `add_money` transition used a directly seeded deposit row;
  the end-to-end provider deposit -> credited -> checklist path is
  exercised by `FundingSmokeTests` plus this read path.
- Screening-hit approval path (`approved_screening_hit`) is covered by
  existing compliance tests, not re-run here.
