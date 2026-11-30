# Addon Phase 2 Verification Evidence

Identity and Profile, second pass over
`addon_verify_phase/02_Identity_and_Profile.md`. Branch
`addon/phase-02-identity-profile`. Live stack: smoke compose on
127.0.0.1:5081, Mailpit on 18025, real PostgreSQL 17.

## Step 1 classification

| Item | Status | Evidence |
|---|---|---|
| Sign-up, email verification, login, device verification | Verified Complete | `Identity_Journey_Signup_To_Deletion_Cancel` smoke test; live curl signup -> verify -> login -> `authenticated` |
| Access + rotating refresh, reuse detection | Verified Complete | Live: refresh returned new pair; replaying the rotated token answered 409 `auth.refresh_conflict` per the grace-window rule in `08-identity-module.md` |
| Logout current device, logout others | Verified Complete | `POST /auth/logout` -> "Signed out."; `POST /account/sessions/revoke-others` exists and is covered by `SessionApiTests` |
| Device/session registry | Verified Complete | `GET /account/sessions`, `/account/devices`, revoke endpoints; `DeviceListItem` carries name, platform, trust, last seen |
| Profile read | Verified Complete | `GET /account/me` returns id, email, names, flags, roles, onboarding |
| Profile update (names, hide balance, base currency, mode) | **Missing** | No mutating profile endpoint existed; `users` had only `full_name` |
| Avatar upload/storage/URL | **Missing** | No avatar field, endpoint or object storage anywhere in the codebase |
| Auth middleware, expired/tampered/missing tokens | Verified Complete | Bearer handler; live 401 `auth.unauthenticated` on all new endpoints without a token; integration suite covers tampered/expired |
| Rate limits and lockouts | Verified Complete | `ThrottleService`, throttle buckets, `Login_Brute_Force_Hits_Rate_Limit_For_Existing_And_Unknown_Email` smoke test, uniform signup response |
| Account deletion path | Verified Complete | `deletion-request`/`deletion-cancel`, scheduled anonymization job; smoke journey ends in deletion-cancel |
| Provisioning hook for Phase 3 accounts | Partial | Ledger creates accounts lazily inside `EnsureAccountsAsync` on first journal write under a unique key, so exactly-once holds without a signup hook; flagged for Phase 3 to decide on eager provisioning |

## What was built

- `users` columns: `first_name`, `last_name`, `hide_balance`,
  `base_currency` (default `USD`), `preferred_mode`
  (`practice`/`real`), `avatar_content` bytea + `avatar_content_type`.
  Migration `20261130190016_AddProfilePreferencesAndAvatar` also extends the
  `security_events` check constraint with `ProfileUpdated`.
- `PUT /account/me`: merges provided profile fields, validates names
  (letters, spaces, `.'-`), currency shape and mode values; returns the full
  updated profile. Naturally idempotent, exempt from replay storage.
- `PUT /account/me/avatar`: raw image body, PNG/JPEG/WebP content types,
  magic-byte signature check, 256 KB cap (413 `request.too_large` beyond).
  `GET /account/me/avatar` streams the stored bytes; `DELETE` clears them.
  Avatar bytes live in the `users` row: the codebase has no object storage
  and DB storage keeps the image inside the account lifecycle and
  anonymization boundary.
- `GET /account/me` now returns `firstName`, `lastName`, `hideBalance`,
  `baseCurrency`, `preferredMode`, `avatarPath`.
- Anonymization now also clears names, preferences and avatar, and removes
  the `onboarding_profiles` row (previously retained).
- `IdentityResults.Error` gained an optional `statusCode` override for the
  413 avatar path.

## Live evidence

- `PUT /account/me` -> 200, profile echoes `baseCurrency: "NGN"` (input
  `ngn` normalized), `hideBalance: true`, `preferredMode: "practice"`.
- `PUT /account/me/avatar` with PNG bytes -> 200; `GET` returns
  `Content-Type: image/png` and identical bytes; `DELETE` -> 200;
  subsequent `GET` -> 404 `resource.not_found`.
- Wrong content type -> 400 `validation.failed`; oversized -> 413;
  forged PNG signature -> 400.
- All four endpoints without a token -> 401 `auth.unauthenticated`.
- Refresh rotation and replay-conflict verified live (above).

## Tests

- `tests/AskVest.IntegrationTests/Identity/ProfileApiTests.cs`: 5 tests, all
  pass against real PostgreSQL (update round-trip, invalid values, avatar
  lifecycle, wrong-type/oversize/spoofed-signature rejections, auth
  requirement).
- Identity integration suite: see run note below.
- Unit: 858 total; one unrelated timing flake
  (`PasswordHasherTests.Production_Parameters_Meet_Duration_Bounds`,
  argon2id 5921 ms vs 5000 ms bound while the Release image build saturated
  the CPU) passed on rerun in isolation.
- Architecture: 109 passed.

## Open items

- Avatar storage is DB bytea, not object storage; revisit if a blob store is
  introduced (backlog candidate).
- `PUT /account/me` uses merge semantics (omitted fields keep values);
  documented on the endpoint summary.
- Concurrent same-email signup relies on the unique index plus retry path in
  `SignUpService`; covered by existing tests, not re-run as a dedicated
  stress pass this phase.
