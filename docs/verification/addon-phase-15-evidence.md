# Phase 15 evidence: Gifts

Spec: `addon_verify_phase/15_Gifts.md`. Decisions locked with the user before
building: gifts carry both cash and tokenized units; the recipient is an
existing user addressed by email; there is no account claiming, the claim code
binds to the recipient's verified email at claim time.

## What was built

New module `AskVest.Modules.Gifts` (schema `gifts`, table `gifts`):

- `POST /api/v1/real/gifts` - create a cash or token gift. The value is held in
  the sender's real book via a `gift_hold` journal inside the same transaction
  as the gift row and the idempotency record. Cash gifts name an `assetCode`;
  token gifts name a `tokenId` resolved through `ICatalog`. The plaintext claim
  code is returned exactly once; only its SHA-256 hash is stored.
- `GET /api/v1/real/gifts` and `GET /api/v1/real/gifts/{id}` - sent and
  received lists plus owner-scoped detail. Unrelated users get
  `resource.not_found`.
- `POST /api/v1/real/gifts/{id}/cancel` - sender-only; releases the hold via a
  `gift_release` journal and notifies the recipient (`gift_cancelled`).
- `POST /api/v1/real/gifts/claim` - the addressed recipient redeems the claim
  code. The hold converts to a `gift_claim` journal crediting the recipient.
  Wrong user or bad code returns `gift.claim_invalid` (403); the sender
  claiming their own gift is rejected the same way; repeated failures trip a
  per-gift attempt lockout (`gift.claim_locked`, 429). Successful claims are
  idempotent on replay.
- `GiftExpiryJob` - background service releasing `pending` gifts past
  `expires_at` back to the sender (`gift_release` journal, `gift_expired`
  notification). Config: `Gifts:ExpiryJobIntervalSeconds` (floor 30s),
  `Gifts:ExpiryJobBatchSize`, `Gifts:ExpiryDays` (default 30),
  `Gifts:ClaimMaxAttempts`.
- Limits: `MaxPendingOutgoing`, `MaxSentPerDay`, `MaxReceivedPerDay`,
  `MaxCashAmount`, `MaxTokenQuantity` - violations return `gift.limit_exceeded`
  (429).
- Notifications: `gift_sent`, `gift_claimed`, `gift_cancelled`,
  `gift_expired` via `INotifications` with per-gift dedupe keys.
- Activity feed: gifts surface as `gift:{id}` items of type `gift` in
  `GET /api/v1/real/activity`, with `related` detail on the item endpoint.
- Identity: `IUserDirectory.FindUserIdByEmailAsync` and
  `VerifyEmailOwnershipAsync` added so Gifts resolves recipients without
  touching Identity internals.
- Ledger reason codes added: `GiftHold`, `GiftClaim`, `GiftRelease`.

## Automated verification

- `GiftsApiTests`: 8/8 pass against real PostgreSQL (Testcontainers) - create,
  list, hold accounting, token gift, cancel release, claim transfer,
  expiry release, claim lockout, activity feed merge, cross-user isolation.
- `GiftsBoundaryTests` (architecture): module boundary rules pass; Portfolio
  allow-list updated for the new `IGiftsActivity` dependency.
- Regression: 887 unit, 123 architecture, 31 portfolio activity-feed tests all
  green. Build clean, zero warnings.

## Live HTTP evidence (`addon-phase-15-raw-http.log`)

Stack: `docker-compose.yml` + `docker-compose.smoke.yml`, fake providers,
`Gifts__ExpiryJobIntervalSeconds=30`, `Gifts__ClaimMaxAttempts=5`.

- Three users (sender A, recipient B, unrelated C) signed up, verified via
  Mailpit, accepted consents, declared NG, passed the quiz, set a PIN and were
  KYC-approved through the signed fake webhook.
- A funded with USD 200 via the diagnostics ledger post (smoke-only probe).
- Negatives: unknown recipient email and self-gift both 400
  `gift.recipient_not_found`; negative amount 400 `validation.failed`;
  unauthenticated create 401.
- Cash gift 60 USD to B: 201 with a one-time 32-char claim code; A's balance
  moved 200 -> 140 available / 60 held.
- Create replay with the same Idempotency-Key: 409 `idempotency.key_reused`
  (claim code is a secret, so create is exempt from response replay and the
  key collision is caught by the gift's own unique constraint).
- Lists: A sees the gift `direction: sent`, B sees `direction: received`,
  detail works for B and 404s for C.
- Claims: C (not addressed) 403 `gift.claim_invalid`; A (sender) 403; wrong
  code for B 403. B's real claim: 200, balances moved to A 140/0 held and
  B 60/0 held. Claim replay with the same key returns the stored 200; a new
  key on the claimed gift returns 409 `gift.not_claimable`.
- Notifications verified live: B received `gift_sent`, A received
  `gift_claimed`, B received `gift_cancelled` after the cancel below, A
  received `gift_expired` after expiry.
- Token gift: A credited 5 SMPNVDA1, gifted 3 to B; held 3, after claim A 2/0
  and B 3 available.
- Cancel: gift of 25 USD cancelled by sender (200), second cancel 409
  `gift.not_claimable`, hold released (A back to 140/0), B notified.
- Expiry: gift of 10 USD created, `expires_at` forced into the past via SQL;
  the expiry job flipped it to `expired` within one 30s interval, released the
  hold (A back to 140/0) and sent `gift_expired`.
- Activity feed: `type=gift` returns all four gifts for both A (side sent)
  and B (side received); C sees an empty feed; item detail returns 200 for the
  sender with a `related` payload and 404 for C.
- Database state: `gifts.gifts` shows claimed/cancelled/expired rows with
  only `claim_code_hash` prefixes stored (plaintext never persisted);
  `notifications.notifications` shows exactly one row per gift event keyed by
  `gift:{id}:{event}` dedupe keys; `ledger.journals` shows `gift_hold` x8,
  `gift_claim` x4, `gift_release` x4 across both evidence runs.

## Honest gaps

- The claim-code lockout threshold was exercised in integration tests; the
  live run used `ClaimMaxAttempts=5` but only produced single failed attempts,
  so `gift.claim_locked` is proven by tests, not by this HTTP log.
- `MaxPendingOutgoing`/daily limits are covered by integration tests; the live
  run did not hit them.
- Expiry timing was accelerated by editing `expires_at` directly; the job
  interval itself was set to the 30s floor for the smoke stack.
