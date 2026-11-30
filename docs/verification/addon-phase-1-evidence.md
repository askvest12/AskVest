# Addon Phase 1 Re-verification Evidence

Second pass over `addon_verify_phase/01_Foundation_and_Conventions.md` against
the running stack. Environment: .NET 10, Docker, smoke stack on
`docker-compose.yml + docker-compose.smoke.yml` (api on 127.0.0.1:5081) and
the base stack with `docker-compose.dev.yml` (api on 127.0.0.1:5080,
`MarketData__Enabled=false`). Branch `addon/phase-01-foundation-verify`.

## Classification before fixes

| Item | Status | Evidence |
|---|---|---|
| Envelope on malformed JSON body | Broken | `POST /api/v1/real/funding/deposit-intents` with `{bad json` returned 500 `server.unexpected`; `DuplicatePropertyCheckMiddleware` called `JsonDocument.ParseAsync` uncaught |
| `RequestLimits:MaxBodyBytes` enforcement | Partial | Configured 1 MB but never applied; a valid 1.1 MB JSON body was accepted, only Kestrel's 30 MB default applied |
| Base compose + dev override boot | Broken | `MarketData__Enabled=false` skipped module registration while Trading/Wallets/Portfolio/Practice/Assistant require `IMarketData`; DI validation crashed startup |
| Correlation id on 429 | Partial | Rate limiter ran before `CorrelationIdMiddleware`; 429 bodies carried `correlationId: null` |

All other Step 1 items re-verified live and unchanged: health live/ready
(503 `service.unavailable` on database stop, recovers), migrator idempotent,
CORS, timeouts, graceful shutdown, duplicate-property `validation.failed`,
OpenAPI/Scalar, envelope on 404/401/400.

## Fixes

- `DuplicatePropertyCheckMiddleware` catches `JsonException`, resets the body
  position and lets model binding answer `request.malformed`; one error shape
  for every bad body.
- `Program.cs` sets Kestrel `MaxRequestBodySize` from
  `RequestLimits:MaxBodyBytes` (default 1 MB). Webhook endpoints keep their own
  smaller caps (`Funding:MaxWebhookBodyBytes` <= 1 MB,
  `KycWebhookService.MaxBodyBytes` 16 KB), all under the global limit.
- `MarketDataModuleExtensions` registers `DisabledMarketData` when
  `MarketData:Enabled=false`: latest-price reads report `usableForExecution`
  false and candle reads fail with `marketdata.unavailable`, so dependent
  modules resolve and fail closed instead of crashing DI.
- `CorrelationIdMiddleware` now runs before `UseRateLimiter`, so 429 and every
  other response carries `X-Correlation-Id` / `correlationId`.

## Live evidence after fixes

- Malformed JSON: `POST .../deposit-intents` `{bad json` -> 400
  `idempotency.key_missing` (no key) and 401 `auth.unauthenticated` (with key);
  never `server.unexpected`. Unit tests prove pass-through to model binding.
- Oversized body: 1.1 MB JSON -> 413 `request.too_large` envelope with
  `correlationId`; previously accepted.
- Dev stack: `docker compose -f docker-compose.yml -f docker-compose.dev.yml
  up -d --wait` -> all containers Healthy, `/health/ready` Healthy, background
  jobs running, no DI errors. Previously crashed at startup.
- Rate limit: 130 parallel requests to `/api/v1/watchlist` on the dev stack
  (default 120/min) -> 120 x 401 then 10 x 429 with `Retry-After: 60` and a
  populated `correlationId`. Smoke stack raises the limit to 10000 by design.

## Tests

- `tests/AskVest.UnitTests/DuplicatePropertyCheckMiddlewareTests.cs`: 3 new
  tests (malformed JSON passes through with body reset, duplicate property
  rejected with `validation.failed` envelope, valid JSON passes through).
- `dotnet test` unit: 858 passed, 0 failed. Architecture: 109 passed, 0 failed.
- Solution builds with 0 warnings.

## Open items

- `correlationId` remains a fifth envelope field alongside the four fields in
  the phase document; kept as the established convention.
- ASP.NET's own "Request starting" log still emits `QueryString`; no current
  endpoint takes secrets in query, flagged for review if one is added.
- Disabled market data path is proven at DI/boot level; an authenticated
  end-to-end `marketdata.unavailable` response was not exercised (requires a
  funded test session).
