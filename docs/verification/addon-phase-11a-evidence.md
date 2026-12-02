# Phase 11A evidence: Crypto deposit flow adaptation

Spec: `addon_verify_phase/11A_Crypto_Deposit_Flow_Adaptation.md`. Decisions
locked with the user before building: deposited crypto converts to the USD
cash balance on the real account; the token-row dollar figure is the token's
USD price; deposit addresses require the same real-eligibility gate as every
other `/real` route; operator release of held deposits goes through
`IWalletsOperator` (no operator HTTP surface exists anywhere in the codebase,
matching the trading quarantine pattern); "BASE" is configured as the native
asset on Base (`eip155:84532`/`eip155:8453`), not a token.

## What was built

Adaptation of the existing Wallets deposit model, not a parallel system:

- `Deposit.Method` plus `AssetSymbol`, `AssetContract`, `UsdAmount`, `Rate`,
  `RateSource`, `Confirmations`, `RequiredConfirmations` columns (migration
  `CryptoDepositFields`). Custody-detected deposits carry `method=crypto`;
  fiat deposits stay in the Funding module and never reach this table.
- `Wallets:CryptoDeposits` configuration (`CryptoDepositOptions`): cash asset
  code and scale, stablecoin par tolerance, and the asset/network catalog.
  Each network carries chain id, contract (`native` sentinel or token
  contract), display name, minimum, required confirmations, ETA text,
  payment-link template and warnings; `Enabled=false` lists the pair but
  refuses deposits. Sample config covers XLM (stellar), BNB (eip155:97/56),
  SOL (solana), ETH-on-Base (eip155:8453 family) and USDT/USDC.
- `CryptoDepositCatalog`: resolves `(chainId, contract)` to an asset+network
  pair, computes the USD conversion, and holds on `rate_unavailable` or
  `rate_off_peg`. `SetRateOverride` backs the diagnostics probe.
- New chain family `svm` (`SvmChainFamilyHandler`): CAIP-2 `solana:*` ids,
  base58 address validation, `solana:` asset prefix. Registered alongside
  `evm` and `stellar`; sample catalog gained BSC, Base and Solana chains.
- `GET /api/v1/deposits/methods` - per-caller method availability with
  status and reason (`verification_required`, `no_networks`).
- `GET /api/v1/deposits/crypto/assets?q=` - searchable catalog by symbol and
  name; each asset lists every network with status so the app can render the
  Change choices. The row dollar figure is `priceUsd` (the token's USD
  price), matching decision 4.
- `GET /api/v1/real/deposits/crypto/address?asset=&network=` - get-or-create
  deposit instruction for one pair. Reuses the per-chain `WalletAddress`
  row, so concurrent first calls produce exactly one address; returns
  address, memo, minimum, confirmations, ETA, warnings, `usdRate`,
  `priceUsd` and an optional `paymentLink`. Unknown or disabled pairs are
  refused with specific errors; the `RealEligible` policy gates issuance.
- Deposit lifecycle: `ProcessDepositAsync` detects configured pairs at
  insert time; `ResolveCryptoDepositAsync` holds on `network_disabled`,
  `below_minimum`, `verification_required` (via `IComplianceEligibility`),
  `rate_unavailable` and `rate_off_peg`, screens the sender through the
  shared `ScreenDepositAsync` (hit quarantines, provider error stays
  pending), then registers/adopts the cash asset scale and posts one
  `Deposit` journal `SystemClearing -> UserAvailable` on `Book.Real` with
  idempotency key `wallets:deposit:{id}:credit`. `WalletsDepositCredited`
  outbox message preserved.
- Reversals: `CustodyDepositFinality.Reversed` plus `Confirmations` /
  `RequiredConfirmations` on `CustodyDeposit`; `FakeCustodyProvider` ramps
  confirmations across `PendingFinalitySeconds`. Pending -> reversed marks
  the deposit `ignored`/`reversed`; credited -> reversed quarantines as
  `reorg_after_credit` (never silently unwound).
- Operator path: `IWalletsOperator.ResolveHeldDepositAsync` - credit
  re-runs conversion at the current rate, reject marks `operator_rejected`.
- Activity: `IWalletsActivity` feeds `crypto_deposit:{id}` items (type
  `deposit`) into `GET /api/v1/real/activity` with a `related` detail block;
  Portfolio gained a `Wallet` cursor source.
- Notifications: `crypto_deposit_detected`, `crypto_deposit_credited`,
  `crypto_deposit_held`, `crypto_deposit_rejected` under the funding
  category with per-deposit dedupe keys.
- Probes: `POST /api/v1/diagnostics/wallets-crypto-rate` (rate override)
  and `wallets-deposit` now accepts `finality:"reversed"` and confirmation
  counts.

## Automated verification

- `WalletsCryptoDepositTests`: 6/6 pass against real PostgreSQL - methods
  and catalog listing with search, per-chain address get-or-create and
  eligibility gate, detected -> confirming -> credited USD conversion with
  activity and notification assertions, below-minimum and unpriced holds,
  off-peg stablecoin hold, operator release and reject via
  `IWalletsOperator`, reversed finality.
- `CryptoDepositCatalogTests` + `SvmChainFamilyHandlerTests` unit suites
  pass; `CatalogDataReaderTests` updated for the expanded sample catalog
  (10 chains, 10 tokens).
- Regression: Wallets + Portfolio integration filters 44/44, architecture
  125/125, unit Wallets/Catalog/Svm filter 230/230. Build clean, zero
  warnings.

## Live HTTP evidence (`addon-phase-11a-raw-http.log`)

Stack: `docker-compose.yml` + `docker-compose.smoke.yml`, fake custody and
screening, `Wallets__CryptoDeposits__*` config, deposit poll interval 2s.
Script: `scripts/phase-11a-crypto-deposits-evidence.sh`.

- Anonymous calls to methods, assets and the address endpoint: 401.
- Signed-up but not real-eligible user: methods report
  `verification_required` for both paths; the address endpoint answers 403.
- Eligible user: methods report both paths `available`; the asset catalog
  lists XLM, BNB, SOL, ETH-on-Base, USDT and USDC with per-network status
  (testnets enabled, mainnets listed disabled).
- Address lookups: XLM/stellar:testnet, BNB/eip155:97, SOL/solana:devnet
  and USDT/eip155:11155111 all return 200 with address, min deposit,
  confirmations, ETA, warnings, `usdRate` and `priceUsd`; the same chain
  returns the same address. Disabled network (stellar:pubnet) answers 400,
  unknown asset and mismatched pair answer 404.
- Injected 10 XLM on stellar:testnet -> `credited`, `usdAmount` 1.2 at
  rate 0.12 source `config`; USD available 0 -> 1.2.
- Injected 0.5 XLM (below the 1 XLM minimum) -> `held` with
  `detailCode=below_minimum`.
- USDT rate overridden to 0.50 (outside the 0.02 par tolerance) -> 10 USDT
  on Sepolia `held` with `detailCode=rate_off_peg`, `rateSource=override`;
  override cleared afterwards.
- Injected reversed BNB on eip155:97 -> `rejected` (`state=ignored`,
  `detailCode=reversed`), never credited.
- Injected 0.1 SOL on solana:devnet (the new `svm` family end to end) ->
  `credited`, `usdAmount` 15 at rate 150; USD available 1.2 -> 16.2.
- `GET /api/v1/real/activity?type=deposit` lists all five deposits as
  `crypto_deposit:{id}` items with detected/confirming/credited/held/
  rejected statuses; item detail returns the `related` block; a second
  real-eligible user gets `resource.not_found` on the same feed id.
- Notifications: `crypto_deposit_credited` (twice, correct amounts),
  `crypto_deposit_held` (twice), `crypto_deposit_rejected` (once), all
  category `funding`, book `real`.
- `wallets.deposits` rows carry method, asset symbol/contract, quantity,
  USD amount, rate, rate source, confirmation counts, state and detail
  code; `ledger.journals` shows the deposit reason postings.

## Honest gaps

- Provider integration is the fake custody provider (polling fallback); no
  real chain RPC, webhook signature path or Soroban support exists yet.
  `PrivyCustodyProvider` does not populate the new confirmation fields, so
  Privy-routed chains report 0 confirmations until the adapter maps them.
- Rates are configuration (`UsdRate`/`UsdRateSource=config`) plus the
  diagnostics override; no market-data rate feed is wired in. A null rate
  holds deposits rather than guessing, which is the safe default.
- The spec's deposit reconciliation (provider transfers vs deposits table
  vs ledger) has no dedicated job; dedupe is by `(provider_key,
  provider_deposit_id)` and credit is one idempotent journal per deposit,
  but there is no periodic discrepancy sweep for stuck pending deposits.
  Recorded in `docs/backlog.md`.
- The "confirming" status is transient under the fake provider
  (`PendingFinalitySeconds=1`); it is covered by integration tests but was
  not captured in the HTTP transcript.
- Address issuance is a GET, so it is exempt from idempotency storage by
  design; get-or-create semantics plus the per-chain unique wallet address
  keep it exactly-once. No extra rate limit was added beyond the standard
  authenticated request pipeline.
- The methods endpoint reports region support only through the
  `RealEligible` gate; there is no per-country crypto deposit restriction
  configuration.
