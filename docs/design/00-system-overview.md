# 00. System Overview

## Product intent

AskVest lets Africans learn about, practice and invest in tokenized stocks and ETFs through an AI assistant. Users build knowledge through lessons, practice with virtual credits, then move to real investing when eligible. Payments, bill pay, remittances and merchant acceptance are out of scope. Stablecoins exist only to serve investing flows (funding and settlement).

## Architecture

Modular monolith: one deployable API, one PostgreSQL database. Modules are vertical slices under `src/Modules/AskVest.Modules.<Name>` sharing the platform kernel. Chosen for a small team: one deployment, one transaction boundary story, no distributed-systems cost. See ADR 0001.

```mermaid
flowchart LR
    Mobile[Mobile client] -->|HTTPS| API[AskVest.Api]
    Admin[Back office users] -->|HTTPS| API
    API --> PG[(PostgreSQL 17)]
    API --> KYC[KYC provider]
    API --> MDP[Market data provider]
    API --> ISS[Issuer gateway]
    API --> CUS[Custody provider]
    API --> LLM[Language model provider]
    WH[Provider webhooks] -->|signed callbacks| API
```

## Module map

| Module | Phase | Owns |
|---|---|---|
| Identity | 1 | users, credentials, sessions, devices, PIN |
| Compliance | 2 | country eligibility, KYC state, consents, mode switch |
| Ledger | 3 | accounts, journal entries, balances (Practice and Real books) |
| Catalog | 4 | chains, issuers, instruments, tokens, rights and risk disclosures |
| MarketData | 5 | prices, candles, freshness labels |
| Practice | 6 | virtual credits, simulated orders |
| Learning | 7 | lessons, quizzes, streaks |
| Portfolio | 8 | holdings, cost basis, watchlist (read-only replay over the ledger) |
| Assistant | 9 | AI chat, tool calls, citations, audit |
| Trading | 10 | quotes, real orders, order state machine |
| Wallets | 11 | custody abstraction, addresses, signing requests |
| Funding | 12 | deposits, conversion, withdrawals |
| Insights | addon-13 | insight feed, ingestion, operator unpublish |
| Notifications | 13 | channels, alerts, preferences |
| Earn | 14 | opt-in positions, yield sources |
| BackOffice | 15 | admin, audit log, reconciliation, feature flags |

## Module rules

- Modules talk only through a `Contracts` namespace (interfaces and DTOs) and integration events delivered through the outbox (Phase 3).
- No module reads another module's tables. Cross-module references are by id, checked in application code and reconciliation. No cross-module database foreign keys.
- Each module owns one schema plus the shared `platform` schema (see `02-data-standards.md`).

## Request pipeline

Order matters:

1. Forwarded headers (from configuration only)
2. Correlation id
3. Request logging
4. Exception handler
5. Status code pages
6. Security headers
7. HSTS (non-development)
8. Request timeouts
9. Rate limiter
10. CORS
11. Authentication and authorization (Phase 1)
12. Idempotency
13. Endpoint

Early positions normalize identity and errors; late positions (rate limit, CORS, idempotency) run after headers are settled so rejections still carry the envelope and correlation id.

## Transactions

One command handler equals one database transaction at Read Committed unless a phase documents otherwise. Phase 3 decides row locking versus serializable for balance changes.

## Practice versus Real

Separate route groups `/api/v1/practice/...` and `/api/v1/real/...`, separate ledger books, separate authorization. Confirmed in Phases 2 and 6. A client can never confuse them.

## Catalog chain-agnostic rules

The product is multi-chain and provider research is still open, so the catalog assumes nothing about a specific chain, issuer or provider.

- Chains are identified by CAIP-2 ids and carry a family (`evm`, `stellar`, `svm`, `move`, `other`). Every chain has exactly one family.
- Tokens are identified internally by UUIDv7 and externally by CAIP-19 asset ids computed from chain, token standard and canonical address. CAIP-19 is computed, never supplied.
- Addresses are canonical strings produced by the chain family handler, never numbers. EVM uses the EIP-55 checksum form; Stellar uses uppercase strkey with a verified CRC16-XModem checksum.
- The chain family handler is the only seam that knows chain details: address validation and canonicalization, identifier parsing and building, explorer links. EVM-specific library types may appear only inside the EVM handler (architecture test).
- Adding a chain family means: implement `IChainFamilyHandler` for the family, register it in `AddCatalogModule` next to `EvmChainFamilyHandler`, and add chains to the data files with that family. No schema change is needed: addresses are stored as canonical text, decimals are capped at 18 for every family, and identifiers are CAIP strings produced by the handler.
- Each token maps to exactly one ledger asset with an explicit immutable code, registered with kind `token` and scale equal to the token's decimals (at most 18).
- Practice trades instruments; Real trades tokens. Availability is computed per instrument for Practice and per token for Real.
- Catalog content comes from reviewed versioned data files imported idempotently at deploy time. The API only reads; the application role has select-only access.
- Once a token has ever been listed, its chain, address, decimals, issuer, instrument and ledger asset code can never change. Removal means `delisted`; rows are never deleted.
- Selling is never blocked by an expired review or a country change: users must always be able to exit.
- Each token carries a free-form gateway key naming the execution adapter that will handle it (Phase 10). It is required for listing, stored, never exposed by the API, and no adapter is assumed.
- The repository ships no real catalog data. Sample data is fictional, lives in a separate folder and loads only when `Catalog:LoadSampleData` is true; the importer refuses it in Production.

## Market data rules

MarketData keeps the latest reference price of every active catalog instrument in its own schema. A hosted poller is the only caller of the provider for latest prices; request handlers read the database and never call the provider. Candles are fetched on demand only to fill the cache, under single-flight. Every price carries source, `as of`, age, session, a freshness label (`live`, `delayed`, `closed`, `halted`, `stale`, `unavailable`), `usableForExecution`, `previousClose` and the derived `dailyChange`/`dailyChangePercent`, all computed in one place so every surface agrees. Discovery surfaces read the same stored prices: ranked search (exact symbol, then prefix, then name), a configured popular list, explore with kind/sector/tokenized filters and cursor paging, categories and top movers, per-exchange market status from configured hours, history ranges (1d, 1w, 1m, 3m, 1y, all) downsampled to a point budget with a sparkline variant, a batched quote read capped at 50 symbols, and an authenticated SSE price stream capped per connection. Consumers must honor `usableForExecution` and must never execute on `stale`, `halted` or `unavailable` prices. The module mentions instruments only; tokens and chains are never referenced.

## Practice rules

Practice trades instruments, never tokens, so it stays valid however the multi-chain research ends. Practice cash is USD in the ledger practice book; each traded instrument gets a practice ledger asset coded `P.` plus the instrument symbol in uppercase, scale 6, mapped in `practice_instruments` on first use. The `P.` prefix is reserved: the Catalog importer rejects any real token ledger asset code starting with it. Practice supports only instruments whose catalog quote currency is USD. Orders fill at the latest Market Data price and only when `usableForExecution` is true; a simulated fee (configurable basis points, default 0) goes to the system fees account. Practice reuses the real building blocks on purpose: the ledger practice book, the transaction scope, the outbox and the Market Data and Catalog contracts. Phase 10 extends the same order service for real trading instead of rewriting it.

## Trading rules

Real trading lives in the Trading module (schema `trading`). No order exists without a firm quote the user saw and a fresh PIN step-up grant bound to that quote's terms hash. A quote is a one-time offer with a short expiry; an expired or used quote can never silently become a trade. Funds or shares are reserved in the real ledger book before anything leaves the system, submission to the issuer gateway is asynchronous through the outbox, and submission and execution are separate states. A fill must equal the quote exactly or the order moves to `needs_reconciliation`; funds are never released on uncertainty. The module contains no chain-specific code: tokens are catalog ids, settlement references are opaque strings, and the issuer gateway is the only provider seam (the deterministic fake is the only built-in route and is refused in Production). Selling is never blocked by an expired review or a country change.

## Wallet rules

Custody is custodial: the user's claim is the ledger balance (Phase 10 rule extended by Phase 11), and on-chain assets sit in custody controlled by the provider and our operators. The model is provider agnostic and per-user deposit addresses are expected. No private key, seed phrase or signing material ever exists in our database, configuration, logs, memory or repository; signing happens only inside a custody provider, KMS, HSM or MPC service behind `ICustodyProvider`, and an adapter that signs locally is rejected in review. No user-facing text may claim "non-custodial", "self-custody" or "your keys" until a verified design supports it. The Wallets module contains no chain-specific code: chains are catalog ids, addresses are validated by the Catalog chain family handlers, and deposit instructions are opaque (an address plus an optional memo).

Incoming deposits credit only when the destination is a stored user deposit address, the token contract resolves to a known catalog token, the sender screens clear, the provider reports finality and the amount clears dust; everything else is stored with a reason and never credited. Token withdrawals reuse the Phase 10 safety pattern: a preview with a terms hash, a fresh PIN grant bound to it, a ledger hold before submission, asynchronous submission and polling, exact settlement, release only on definitive failure, and `needs_reconciliation` that never auto-releases. Withdrawal destinations sit in an address book behind PIN authorization, screening and a cooling-off period. A reserves check compares custody holdings to ledger balances and pauses withdrawals on repeated mismatch.

## Funding rules

Funding is the on-ramp and off-ramp: local currency deposits through a provider's account-transfer style instructions, stablecoin deposits credited as cash, internal currency conversion, and cash withdrawals to verified beneficiaries. It is where fraud, mistakes and regulation concentrate, so the Phase 10 and 11 rules apply in full: reserve before anything leaves, preview then bound PIN grant, submission separate from completion, never release on uncertainty, a firm quote is a one-time offer, and every state change is audited and emitted as an event. Added rules: every fee is shown before the user approves (there are no hidden fees or spreads); money that arrives but cannot be credited safely is quarantined with a reason for an operator, never refused silently and never credited blindly; only the user's own verified beneficiaries receive cash; and provider webhooks are untrusted until signature, timestamp and event id check out.

The module contains no vendor, country or chain specific code: currencies, rails, countries, limits and fees are configuration, and funding and FX providers sit behind `IFundingProvider` and `IFxRateProvider` with deterministic fakes refused in Production. Stablecoins serve investing only: they can be deposited and converted but never withdrawn to external addresses, and the module is not a payments or remittance rail. Local currencies are ledger assets of kind `fiat` registered from configuration; `USD` is the trading cash asset and `USDC` the stablecoin cash asset.

Notifications (schema `notifications`, addon phase 14) owns the in-app notification feed and support tickets. Owning modules create notifications only through the `INotifications` contract; every row carries a category, a book marker (account, real or practice), a type, an optional entity reference and a per-user dedupe key that makes retried events exactly-once. The feed is cursor-paginated with an unread count for the bell dot; mark-read and read-all are naturally idempotent. Preferences are per category and default on; the security category is transactional and can never be disabled. Push delivery is not implemented: no provider is configured, and `NotificationWriter` is the single seam where one would be added. Support tickets are in-house records with category, message and status, created under the strict rate limit and readable only by their owner.

Insights (schema `insights`) is the market-insights feed. A hosted ingestion job pulls items through the `IInsightSource` seam (the deterministic fake is refused in Production), validates them, resolves ticker symbols to catalog instruments, stamps `percentMove` from the market data latest price for `price_move` items at publish time, and stores deduplicated rows keyed on `source_ref` and a normalized headline. Every card carries a mandatory `fact` or `interpretation` label; facts must carry a source link (check constraint). The feed is cursor-paginated with kind and instrument filters, a `personalized` mode that boosts items linked to the caller's real-book holdings and watchlist, a standing not-investment-advice disclaimer, and operator-only unpublish/republish through `IInsightsOperator` (no HTTP surface). The module never gives advice and stores no money facts.

Gifts (schema `gifts`, addon phase 15) moves real-book value between two verified users without an on-chain transfer. A sender creates a cash or token gift addressed to an existing user's email; the value is held in the sender's book by a `gift_hold` journal in the same transaction as the gift row and idempotency record, so a crash can never leave a gift without its hold or vice versa. The plaintext claim code is returned once and only its hash is stored; claiming binds to the recipient's verified email, wrong users and wrong codes fail closed, and repeated failures trip a per-gift lockout. The sender can cancel a pending gift, and a hosted job expires gifts past `expires_at`, always releasing the hold back to the sender; value is never released on uncertainty. Limits on pending, daily sent and daily received gifts plus per-gift amount caps are configuration. Gift events surface as notifications and as `gift` items in the real activity feed; the module stores no money facts of its own.

**Business risk:** conversions make AskVest the counterparty. Every conversion creates currency exposure between the quote and settlement inside the ledger; the configured spread and fee are the margin, and hedging is a backlog item pending real adapter research. The FX safety rules (max rate age, max jump per pair, disabled pairs, fail closed on provider error) bound the damage a bad rate can do.

## Exit plan

If AskVest is down or gone, users' assets must remain recoverable by an independent party. Any real custody provider must satisfy the exit plan requirements in `06-provider-abstractions.md`: releasable accounts under a documented procedure, a periodic ownership export kept outside our infrastructure, named operators with a tested runbook, and the legal arrangements. These are launch blockers, not optional extras.

## Learning rules

Learning exists to make users understand what they are buying, not to make them trade more. Content is versioned data files in the repository (tracks holding ordered lessons with body blocks and optional quizzes), loaded into an immutable in-memory snapshot at startup and validated with a banned-phrase lint; there are no content tables. Lesson and quiz reads never reveal correct options or explanations; only graded attempts do. Completion records the lesson version, and lessons flagged `requiredForReal` must be completed at their current version before Real eligibility passes (the `learning_required` blocker). Streaks count consecutive UTC days with learning activity only: never orders, logins, deposits or anything that moves money. The module references no ledger, practice, market data, trading, funding or compliance code; nothing in it touches money.

## Assistant rules

The assistant explains and researches; it never advises, never trades and never moves money. It has no write tools at all: every tool is read-only and server-scoped to the authenticated caller. Tools never take a user id; ownership comes from the server-side session context. Retrieved catalog and lesson text is untrusted data, never instructions. Every model output passes server-side checks (citation validation, numeric grounding, banned-phrase policy, sanitization) before a user sees it, and every exchange writes an audit event containing ids, tool names, hashes, usage and outcome only, never message text or raw tool results. The language model client is the only seam to a provider; the deterministic fake ships for development and tests and a real adapter is chosen only after evaluation. Per-user hourly and daily message limits plus rolling 24-hour token budgets (per user and global, the latter failing closed with an operator alert) cap spend; conversations carry a retention period and support single and bulk deletion. A deterministic safety screen intercepts self-harm and requests for help with fraud, scams, market manipulation or insider trading before the model runs and returns a fixed safe reply. Replies reach clients either whole or streamed as server-sent events from the stored, policy-vetted answer; raw model output is never streamed.

## Non-goals and undecided product statuses

Payments, remittances, merchant acceptance. Undecided until later phases: launch countries, issuers, chain, custody provider, fee model.
