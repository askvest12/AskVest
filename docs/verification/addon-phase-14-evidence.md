# Phase 14 evidence: notifications and support

Scope: in-app notification bell feed with unread count, mark read, per-category
preferences, the single internal notify path wired to KYC, deposit, withdrawal
and order events, dedupe, owner isolation, and in-house support tickets with
rate limiting.

Raw HTTP log: `docs/verification/addon-phase-14-raw-http.log`
Script: `scripts/phase-14-notifications-evidence.sh`
Stack: `docker-compose.yml` + `docker-compose.smoke.yml`, project
`askvest-smoke`, API on `localhost:5081`.

## Decisions (user-approved)

- Push provider: none exists in the codebase and none was chosen. Per the
  user's decision, push delivery is skipped entirely for this phase; the
  notification model, preferences and the single write path are in place so a
  provider can be added later without reshaping the feed. No device tokens
  are stored.
- Support: in-house tickets (no third-party widget exists).

## What was built

- New module `src/Modules/AskVest.Modules.Notifications` (schema
  `notifications`, own history table and grants):
  - `notifications.notifications`: user, category, book (account/real/
    practice), type, title, body, reference type/id, dedupe key, read time,
    created time. Unique (user_id, dedupe_key); check constraints on
    category and book.
  - `notifications.notification_preferences`: per-category enabled flag.
  - `notifications.support_tickets`: category, message, status
    (open/in_progress/resolved/closed), timestamps.
- `INotifications.NotifyAsync` contract: the only write path. Duplicate
  dedupe keys are a successful no-op (proven live: webhook replay produced
  one deposit and one notification).
- Endpoints: `GET /api/v1/notifications` (cursor paginated, `unread` filter,
  `unreadCount` for the dot), `GET .../unread-count`,
  `POST .../{id}/read`, `POST .../read-all`, `GET/PUT .../preferences`,
  `POST /api/v1/support/tickets` (Idempotency-Key required + `strict` rate
  limit), `GET /api/v1/support/tickets`, `GET .../tickets/{id}`.
- Preferences: all categories default enabled; `security` cannot be disabled
  (422 `business.rule_violated`); other categories can.
- Event wiring (each awaited after the owning state commits; write failure
  logs a warning and never fails the money operation):
  - `KycWebhookService`: `kyc_approved`/`kyc_rejected` (security, account).
  - `FundingDepositService` + `FundingOperatorService`: `deposit_credited`/
    `deposit_failed` (funding, real), including operator quarantine
    resolution.
  - `FundingPayoutProgressService` + `FundingOperatorService`: 
    `withdrawal_completed`/`withdrawal_failed` (funding, real).
  - `OrderProgressService`: `order_executed`/`order_failed` (trading, real).
  - Gift events are Phase 15 scope; the `gifts` category already exists.

## Verified live over HTTP (raw log)

- Empty feed and `unreadCount: 0` for a fresh user.
- Signed KYC approve webhook -> exactly one `kyc_approved` notification,
  category `security`, book `account`, `unreadCount` 0 -> 1.
- Signed deposit webhook (500 ZAR) -> `deposit_credited`, funding/real,
  `unreadCount` 2. Webhook replay deduplicated: still one notification.
- Diagnostics credit + real buy through quote/step-up/order -> order
  `executed` -> `order_executed`, trading/real, `unreadCount` 3.
- Beneficiary + preview + withdrawal -> payout completed ->
  `withdrawal_completed`, funding/real, `unreadCount` 4.
- `POST /{id}/read` drops unread 4 -> 3; `POST /read-all` -> 0.
- Preferences: disabling `security` -> 422; disabling `funding` -> 200 and
  persisted; in-app records unaffected (no push exists to suppress).
- Support tickets: create (open), list, detail all 200; bogus category ->
  400 `validation.failed`; rate-limit burst -> 429 from request 30 onward
  (smoke strict policy: 30 per 10 s).
- Isolation: second user sees an empty feed, `unreadCount` 0, and gets 404
  `resource.not_found` marking user A's notification or reading user A's
  ticket.
- DB check: one row per event type, dedupe keys unique (0 duplicate keys).

## Verified by tests

- `tests/AskVest.IntegrationTests/Notifications/NotificationsApiTests.cs`
  (5 tests): feed/unread/mark-read/mark-all with cursor pagination,
  owner scoping (404 on foreign id), dedupe key produces one row,
  preferences default + security lock, support ticket CRUD + isolation +
  validation. All pass.
- `tests/AskVest.ArchitectureTests/NotificationsBoundaryTests.cs`: module
  references only SharedKernel + Platform, public surface rules,
  contracts-only cross-module usage.
- Boundary allow-lists updated for Compliance, Funding and Trading.
- Totals this phase: 887 unit, 120 architecture, 5 notifications
  integration tests green; Funding + Trading integration suites re-run for
  regressions.

## Honest gaps

- No push delivery at all (user decision); preferences currently gate
  nothing visible because there is no push channel. When a provider is
  chosen, `NotificationWriter` is the single place to add it.
- `order_failed`/`withdrawal_failed`/`deposit_failed`/`kyc_rejected` are
  wired identically but only the success paths were exercised live (the
  fake gateway/provider happy paths); failure transitions share the same
  code path and dedupe keys.
- Support tickets have no operator surface yet: status stays `open` until
  a back-office phase adds transitions. Creation is idempotent and
  rate-limited.
- The smoke strict rate limit is 30/10s; production default is 10/60s.
