# 03. Money and Ledger Principles

Implemented in Phase 3 by the Ledger module (`src/Modules/AskVest.Modules.Ledger`,
schema `ledger`) plus the Platform transaction scope and outbox.

## Double entry

Every journal is one atomic movement; its entries are signed amounts on accounts.
For every asset in a journal the entries sum to exactly zero, enforced twice: the
application validates before insert and a deferred constraint trigger on
`journal_entries` re-checks at commit. A trade is at least two lines plus explicit
lines for fees, spreads and FX. Ledger rows are immutable: the `askvest_app` role
gets insert and select only on `journals` and `journal_entries`; corrections are
reversal journals, and a journal can be reversed at most once (unique link).

## Books

Two books: `practice` and `real`. Every journal, account, entry and balance
belongs to one book. The database enforces book consistency through composite
keys: an entry's account and journal share its book, and an entry's asset equals
its account's asset. Practice value can never reach a real account; this is
proven at service level and database level.

## Account kinds

`user_available`, `user_held` (funds reserved for pending orders or
withdrawals), `system_clearing` (counterparty for external movements),
`system_fees`, `system_practice_issuance` (source of virtual credits, practice
book only). User accounts can never go negative; the database forbids it via a
check on `account_balances` keyed by the copied `allow_negative` flag. System
accounts may go negative. User and system accounts are created lazily on first
use, relying on the unique constraint plus a follow-up read.

## Balances

Balances are maintained transactionally in `account_balances`, updated in the
same transaction as the entries under row locks. A balance row copies
`allow_negative` from its account at creation and never changes it. Balances
are never cached elsewhere and never appear in logs.

## Concurrency

Read Committed plus explicit row locks. Posting locks the balance rows of every
account in the journal in one deterministic order (sorted by account id) before
changing them. No serializable isolation and no automatic retries. A deadlock or
lock timeout surfaces as `service.unavailable`; the client retries with its
idempotency key.

## Idempotent posting

Every journal carries a unique idempotency key and a content hash. The same key
with the same content returns the original journal; the same key with different
content is `ledger.idempotency_conflict` (409). Inserts tolerate conflicts
without aborting the surrounding transaction (speculative insert plus read-back).
Callers build the ledger key from their own operation id (`module:operation:id`),
never straight from a client header unless prefixed with the user id.

## Precision

Amounts are `numeric(28,18)` in the database. Each asset has a scale (maximum
fractional digits). An amount with more fractional digits than the asset's
scale, a zero amount, or more than ten integer digits is rejected, never rounded.
Seeded assets: `USD` (scale 6, fiat) and `USDC` (scale 6, stablecoin). Other
modules register assets through the contract; registration is idempotent.

## Time

`posted_at` always comes from `TimeProvider`, never the database clock. History
orders by posted at, then journal id.

## No free text

Journals hold a reason code and a reference (module name and entity id), never
user-supplied text.

## Transactions across modules

Platform provides one transaction scope per request. All module contexts in the
same scope share one connection and one transaction. The endpoint commits
explicitly at the end; any failure rolls everything back, including outbox
enqueues. This lets later phases change their own tables, post to the ledger
and enqueue events atomically.

## Outbox

One table in the `platform` schema (`outbox_messages`), written inside the same
transaction as the business change. A hosted dispatcher claims a batch with a
time-limited lease (it does not hold a transaction open), runs in-process
handlers by message type, and marks messages processed. Delivery is at least
once, so handlers must tolerate duplicates. Failures retry with exponential
backoff up to a cap, then the message is marked dead and logged at error level.
An unknown message type is marked processed with outcome `no_handler`.
Processed messages are removed after a retention period; dead messages are
kept. Payloads carry ids only: no secrets, no amounts, no personal data, and
payloads and error fields never hold amounts, balances or account ids.

## Reconciliation

A hosted job pages through all accounts and checks each balance equals the sum
of its entries, and that the sum of all balances per book and asset is zero. A
mismatch is logged at error level with the account id and delta and never
auto-corrected. Provider balances and transactions are reconciled against
ledger state on a schedule (Phase 15 tooling); discrepancies create
reconciliation records, never silent adjustments.

## Audit

Stored for audit: journal entries with idempotency keys, account snapshots at
posting time, provider references, actor identity, and timestamps. Ledger rows
are retained even when personal data is anonymized.

## Journal patterns

Standard journal shapes. Phases 6, 10 and 12 build on these; debit lines are
positive amounts and credit lines negative on the same asset. Amounts balance
per asset.

| Pattern | Reason code | Lines |
|---|---|---|
| Practice credit grant | `practice_credit_grant` | debit `system_practice_issuance`, credit `user_available` |
| Deposit | `deposit` | debit `system_clearing`, credit `user_available` |
| Withdrawal | `withdrawal` | debit `user_available`, credit `system_clearing` |
| Hold | `hold` | debit `user_available`, credit `user_held` |
| Release | `release` | debit `user_held`, credit `user_available` |
| Buy fill | `trade_buy` | debit `user_held` cash, credit `system_clearing` cash; debit `system_clearing` asset, credit `user_available` asset; fee lines debit user, credit `system_fees` |
| Sell fill | `trade_sell` | mirror of buy fill |
| Fee | `fee` | debit paying account, credit `system_fees` |
| Reversal | `reversal` | exact mirror of the reversed journal |
| Adjustment | `adjustment` | explicit correction pairs, always with a reference |
| Practice order fill (buy) | `trade_buy` | USD: `user_available` pays cost plus fee, `system_clearing` receives cost, `system_fees` receives fee; asset: `system_clearing` gives quantity to `user_available` |
| Practice order fill (sell) | `trade_sell` | asset: `user_available` gives quantity to `system_clearing`; USD: `system_clearing` pays proceeds, `user_available` receives proceeds minus fee, `system_fees` receives fee |
| Practice stop hold | `hold` | asset: `user_available` to `user_held` |
| Practice stop release | `release` | asset: `user_held` back to `user_available` |
| Practice stop trigger | `trade_sell` | same lines as a sell fill, but the asset leaves `user_held` |
| Practice reset | `practice_reset` | every non-zero practice balance of the user back to the system accounts, then a fresh `practice_credit_grant` |
| Corporate action split | `corporate_action_split` | position quantity changes with no cost change |
| Dividend | `dividend` | cash received counts as income for the instrument named by the journal reference; no cost change |
| Real order buy hold | `hold` | settlement asset: `user_available` to `user_held` for the total (gross plus our fee plus gateway fee) |
| Real order sell hold | `hold` | token asset: `user_available` to `user_held` for the quantity |
| Real order buy fill | `trade_buy` | settlement asset: `user_held` pays the total, `system_clearing` receives the gross, `system_fees` receives our fee plus gateway fee; token asset: `system_clearing` gives the quantity to `user_available` |
| Real order sell fill | `trade_sell` | token asset: `user_held` gives the quantity to `system_clearing`; settlement asset: `system_clearing` pays the gross, `user_available` receives gross minus fees, `system_fees` receives our fee plus gateway fee |
| Real order release | `release` | exact mirror of the matching hold, keyed `real:order:<orderId>:release` |
| Token deposit credit | `deposit` | token asset: `system_clearing` gives the quantity to `user_available` |
| Wallet withdrawal hold | `hold` | token asset: `user_available` to `user_held` for the gross quantity |
| Wallet withdrawal settle | `withdrawal` | token asset: `user_held` gives the gross quantity; `system_clearing` receives the net quantity, `system_fees` receives the fee in token units |
| Wallet withdrawal release | `release` | exact mirror of the matching hold, keyed `wallet:withdrawal:<id>:release` |

Real trading journals (Phase 10) use ledger keys `real:order:<orderId>:hold`,
`:fill` and `:release`, reason codes `hold`, `release`, `trade_buy` and
`trade_sell`, and reference type `real_order` with the order id. A fill posts
only when the gateway fill equals the quote exactly; the user's cash leg is the
total paid on a buy or the net proceeds on a sell, and both fees land on
`system_fees`. The standing invariant: for every user, the held balance of each
asset equals the sum of reserved amounts of their non-final orders, and each
executed order has exactly one fill journal while each failed or cancelled
order has exactly one release journal and no fill.

Wallet journals (Phase 11) use ledger keys `wallet:deposit:<depositId>`,
`wallet:withdrawal:<withdrawalId>:hold`, `:settle` and `:release`, reason codes
`deposit`, `hold`, `withdrawal` and `release`, and reference types `wallet_deposit`
and `wallet_withdrawal` with the respective ids. A deposit credits only after
the provider reports finality, the token is recognized, the sender screens
clear and the amount is above dust. A withdrawal reserves the gross quantity
before submission; settlement posts the net quantity to clearing and the fee
to `system_fees` in token units; a release mirrors the hold exactly. The
standing invariant: for every user, the held balance of each token equals the
sum of gross quantities of their non-final withdrawals, and each completed
withdrawal has exactly one settle journal while each failed or cancelled one
has exactly one release journal and no settle.

The reserves identity (Phase 11): for every chain and token, the custody
holdings reported by the provider must equal the sum of all non-clearing
ledger balances that custody must cover, that is every user available and
held balance plus system fees for that token. Tokens with any pending deposit
or in-flight withdrawal are skipped for that run; a mismatch in two
consecutive runs pauses withdrawals for that chain and token.

## Fee schedule (Phase 12)

One schedule, all configuration, every fee shown before the user approves.
There are no hidden fees and no hidden spreads.

| Fee | Where configured | Where shown |
|---|---|---|
| Trading fee (our fee plus gateway fee) | Trading options, Phase 10 | quote `ourFee` and `gatewayFee`, order `total` |
| Token withdrawal fee | `Wallets:WithdrawalFees` flat per token, Phase 11 | withdrawal preview `fee` and `netQuantity` |
| Deposit fee | `Funding` deposit fee per currency, default 0 | recorded on the deposit; shown on funding methods |
| Conversion spread and fee | `Funding` pairs: spread basis points plus fee basis points in the target asset | conversion quote `spread`, `fee`, `netAmount` |
| Cash withdrawal fee | `Funding` per currency: flat fee plus basis points | withdrawal preview `fee`, `totalDebited` |

## Fiat journal patterns (Phase 12)

Cash assets are `fiat` (local currencies registered from configuration,
`USD` already exists) and `stablecoin` (`USDC`). Journals follow the same
rules: balanced per asset, ids only in keys and references.

| Pattern | Reason code | Lines |
|---|---|---|
| Fiat deposit credit | `deposit` | currency: `system_clearing` pays, `user_available` receives the provider-reported received amount; provider fee recorded on the deposit row, not a ledger line |
| Conversion | `conversion` | source asset: `user_available` pays gross to `system_clearing`; target asset: `system_clearing` pays net to `user_available` and fee to `system_fees` |
| Cash withdrawal hold | `hold` | currency: `user_available` to `user_held` for the total debited (amount plus fee) |
| Cash withdrawal settle | `withdrawal` | currency: `user_held` gives the total; `system_clearing` receives the net payout, `system_fees` receives the fee |
| Cash withdrawal release | `release` | exact mirror of the matching hold |
| Deposit reversal | `deposit_reversal` | currency: `user_available` gives back up to the available balance to `system_clearing`; any shortfall is recorded on the deposit row and never makes a balance negative |

Funding journals use ledger keys `funding:deposit:<depositId>`,
`funding:conversion:<conversionId>`, `funding:withdrawal:<id>:hold`,
`:settle` and `:release`, with reference types `funding_deposit`,
`funding_conversion` and `funding_withdrawal`.

The standing invariant mirrors Phase 11: for every user and currency, the
held balance equals the sum of totals debited of their non-final cash
withdrawals; each completed withdrawal has exactly one settle journal,
each failed or cancelled one exactly one release journal and no settle.

## Reversal and shortfall rules

A provider-reported reversal of a credited deposit posts a
`deposit_reversal` journal for as much as the user's available balance
allows. The unrecovered remainder is stored on the deposit as the
shortfall, the deposit is marked `reversed`, and a funding restriction is
placed on the user that blocks new cash withdrawals until an operator
clears it. Balances never go negative; the check constraint is the last
line of defense, not the mechanism.

## Reserves model (fiat)

The fiat reserves check compares, per local currency, the provider's
reported settlement balance with what we owe users: every user available
and held balance plus system fees for that currency. Only a shortfall
counts (owing more than the provider holds); excess is logged as
information because treasury sweeps happen outside this system. In-flight
withdrawals skip the run. Two consecutive shortfalls pause cash
withdrawals for the currency through a stored pause that survives
restarts; deposits and conversions continue during a pause. USD reserves
are out of scope. Token reserves stay under the Phase 11 identity.

## Display FX rates

Clients need indicative fiat-to-fiat rates for display only (for example
turning a USD balance into NGN for a Nigerian user). These rates are
configuration, not money facts: `DisplayFx:Rates` maps `FROM_TO` keys such
as `USD_NGN` to a positive decimal rate. `GET /api/v1/fx/rates` returns every
configured pair plus an identity rate of 1 for each currency seen on either
side. Rates are display hints only: they never move money, never feed ledger
postings, and the real conversion path stays with funding providers and
`IFxRateProvider`. Malformed keys and non-positive rates are ignored at
startup.

## Portfolio replay

The portfolio stores no money facts. It asks the Ledger contract for the
user's net movements per journal and asset, summed across the user's
available and held accounts (holds and releases net to zero), in posted
order (posted at, then journal id), paged. The replay starts after the
latest `practice_reset` journal of the user, so a reset starts a new epoch.

Asset kind decides cash versus positions: `fiat` and `stablecoin` are cash,
`token` assets (including `P.` practice assets) are positions. Cost basis is
weighted average cost per asset; fees are part of cost, read from the user's
own cash leg. `trade_buy` adds quantity and cost, `trade_sell` removes both
in proportion (removed cost rounds half up at 6 decimals) and realizes
proceeds minus removed cost, clearing rounding dust into realized profit when
the quantity reaches zero. `corporate_action_split` changes quantity with no
cost change. `dividend` counts as income for the instrument named by the
journal reference. A token `withdrawal` (Phase 11) removes quantity and cost
in the same proportion as a sell but realizes no profit and sets no flag; a
token `deposit` adds quantity with no cost and sets `hasUnclassifiedMovements`.
Other cash-only reasons never touch positions. Any other
movement of a position asset changes quantity with no cost change and sets
`hasUnclassifiedMovements`; an inconsistent oversell applies only what is
held and sets `hasInconsistency` with an error log carrying ids only.

Practice asset codes start with `P.` (for example `P.NVDA`) and are registered lazily on first use with kind `token` and scale 6. The prefix is reserved: the Catalog importer refuses any real token ledger asset code starting with `P.` so practice value can never collide with a real asset. Practice prices arrive in USD; `Practice:CreditsPerUsd` (default 1) converts them to credits, so one credit equals one USD unless configured otherwise.

Practice order-level reads (positions, realized gain on a sell) replay the user's filled `practice_orders` since the latest `practice.reset` event with the same weighted average cost method, so the order surface and the ledger-derived portfolio always agree.

## Portfolio summary, performance and snapshots

The headline balance includes uninvested cash (`includesCash: true` on the
summary response); summary, performance points and holdings all value the
same replayed portfolio, so holdings value plus cash always equals the
headline. Definitions, applied identically in both books: total invested is
the cost basis of currently held units, current value is their market value,
unrealized gain is current value minus cost basis (percent of cost basis),
and realized gain is the sum of gains locked in by sales. Deposits and
withdrawals are never returns.

Today's change compares the live total against the latest `eod` snapshot
before today and subtracts the net external cash flow inside that window:
journals whose reason is deposit, withdrawal, deposit reversal or practice
credit grant (plus reversals of those journals), counting only rows in the
configured cash-equivalent assets so a deposit in a currency the book does
not value cannot distort the figure. A practice reset inside the window
moves cash and positions to system accounts, so contribution math cannot
adjust for it: the response carries `reset_in_window` (summary) or
`reset_in_range` (performance) and no change figure is reported.

`portfolio.portfolio_snapshots` stores one row per user, book, kind and slot.
The snapshot job captures an `intraday` upsert per interval bucket and one
`eod` row per UTC day at the first capture after
`Portfolio:SnapshotEodHourUtc`, under a session advisory lock so only one
instance works. Performance ranges read these points: `1d` uses intraday
slots, `1w`, `1m`, `3m`, `1y` and `all` use eod slots, and the final point is
always the live value. The range change applies the same contribution math
over the window. Missing history returns a short series with
`partialHistory` or the `no_snapshot_history` flag rather than invented
points; an account with no ledger movements returns `empty` with zero
values and no gain figures. All stored values are USD and convert to the
requested display currency at read time through the Phase 3 `DisplayFx`
rates.

## Activity feed

`GET /{practice|real}/activity` is a read model over the sources of truth:
ledger journals, practice orders and funding records. Each source answers a
keyset-paged contract scoped to the caller and book (`posted_at, id`
descending for journals, order time for orders, record time for funding);
the Portfolio `ActivityService` merges the three newest-first streams into
one uniform item (`id`, `type`, `status`, `at`, `title`, `amount`,
`currency`, `instrumentId`, `symbol`, `side`, `referenceId`) and carries a
per-source position cursor so a page boundary can split a source mid-stream
without skipping or repeating items. `type` filters map to reason codes,
order kinds and funding kinds per book; practice books never see funding
items and real books never see practice orders. `GET .../activity/{feedId}`
resolves the prefixed id (`journal:`, `order:`, `funding:`) back to its
source and returns the item plus a source-specific `related` payload; an id
that does not parse or does not belong to the caller answers
`resource.not_found`. All money fields serialize as decimal strings.

## Posting transaction

```mermaid
sequenceDiagram
    participant Caller as Posting service
    participant Scope as Transaction scope
    participant DB as PostgreSQL
    participant Outbox as outbox_messages

    Caller->>Scope: begin (one connection, one transaction)
    Caller->>DB: read journal by idempotency key
    alt key exists
        DB-->>Caller: same hash: return original; else ledger.idempotency_conflict
    else new journal
        Caller->>DB: speculative insert journal + entries (conflict tolerated)
        Caller->>DB: lock balance rows in account id order
        Caller->>DB: check balances (user kinds never negative)
        Caller->>DB: update account_balances
        Caller->>Outbox: enqueue LedgerJournalPosted (ids only)
        Caller->>Scope: commit (deferred trigger re-checks zero sum)
    end
```

## Outbox lease cycle

```mermaid
sequenceDiagram
    participant D as Dispatcher (hosted)
    participant DB as outbox_messages
    participant H as Handler

    loop every dispatch interval
        D->>DB: claim batch (pending and available, lease until now + lease)
        DB-->>D: leased rows
        D->>H: handle(type, payload)
        alt success
            D->>DB: mark processed with outcome
        else failure, attempts left
            D->>DB: release with backoff (available at = now + delay)
        else attempts exhausted
            D->>DB: mark dead, log error without payload
        end
    end
    Note over D,DB: expired leases are reclaimable by any dispatcher
```
