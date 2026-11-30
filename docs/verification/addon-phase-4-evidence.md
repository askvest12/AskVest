# Phase 4 verification evidence: Market Data

Branch: `addon/phase-04-market-data`. Spec: `addon_verify_phase/04_Market_Data.md`.

## Step 1 classification

| Item | Status before | Notes |
|---|---|---|
| Instrument catalog fields | Partial | stock/etf kinds, symbol, name, sector, exchange, country, quote currency, status existed. Missing: `tbill` kind (check constraint), `logoLink` on the cross-module contract and instrument endpoint. |
| Search by symbol and name | Missing | Only catalog-side listing existed; no ranked market-data search. |
| Quote: last, previous close, daily change | Partial | `previousClose` stored and returned, but only populated by the fake provider in the `closed` scenario; no derived daily change anywhere. |
| History ranges 1D/1W/1M/3M/1Y/ALL | Partial | Candles endpoint took raw interval/from/to; no named ranges, no downsampling, no sparkline variant, no `1wk` interval (provider supported it but `ck_candles_interval` rejected it). |
| Popular and Explore | Missing | No endpoints. |
| Provider boundary + caching | Verified Complete | `IMarketDataProvider` is the only seam; poller is the sole latest-price caller; candles cache-first under single-flight; freshness labels and `usableForExecution` enforced. |
| Market open/closed status | Missing | No exchange-hours model. |
| Live streaming | Missing | No push channel. |
| Divergent prices | Verified Complete (after fix) | All surfaces read the same `marketdata.latest_prices` rows; verified identical price across prices/popular/explore/search/stream live. |

## What was built

- `MarketDataPrice` gained `DailyChange` and `DailyChangePercent`, computed in one place from `price - previousClose`; serialized as strings like all money.
- `FakeMarketDataProvider` now reports `PreviousClose` in every scenario (a real feed always has one); the one unit test asserting the old null behavior was updated.
- `MarketDataVocabulary.Intervals` and the `1wk` candle interval: new migration `20261130213401_AddWeeklyCandleInterval` widens `ck_candles_interval`; `CandleIntervalOptions` default for `1wk` (MaxRangeDays 3500, MaxCandles 500).
- Catalog: `InstrumentKind.TBill` plus migration `20261130210114_AddTBillInstrumentKind` widening the kind check constraint; `LogoLink` surfaced on `CatalogInstrument` and the instrument endpoint; `ICatalog.ListTokenizedInstrumentIdsAsync` for the tokenized flag.
- `ExchangeHoursOptions` + `ExchangeStatusCalculator`: per-exchange timezone, open/close `TimeOnly`, weekday set; reports `open`/`closed`/`unknown` plus `nextOpen` in UTC.
- `MarketExploreService`: ranked search (exact symbol, symbol prefix, name), configured popular list, explore with kind/sector/tokenized filters and opaque cursor pagination, categories, top movers, all reading stored prices only.
- `MarketHistoryService`: named ranges mapped to intervals (1d=15m, 1w=1h, 1m/3m=1d, 1y/all=1wk), decimated to a point budget, `sparkline=true` caps at 40 points.
- `PriceStreamHub` + `GET /marketdata/stream?symbols=...`: authenticated SSE, `MaxStreamSymbols` cap (20), heartbeat every `StreamHeartbeatSeconds`, hub published by `PricePoller` after each applied cycle, subscribers cleaned up on disconnect.
- Endpoints: `GET /marketdata/search`, `/popular`, `/explore/categories`, `/explore/top-movers`, `/explore`, `/status`, `/instruments/{id}/history`, `/stream`. Existing `/prices` (batch, cap 50) and `/candles` unchanged.
- Config: `MarketData:Popular`, `MarketData:Exchanges`, `MaxStreamSymbols`, `StreamHeartbeatSeconds` in `appsettings.json` and `docker-compose.smoke.yml` (NASDAQ hours America/New_York 09:30-16:00 Mon-Fri).

## Tests run

- Unit: 873 passed (new: ExchangeStatusCalculator, discovery ranking/decimation, PriceStreamHub, updated fake provider previous-close).
- Architecture: 109 passed.
- Integration: 47 MarketData tests passed including new `MarketDataDiscoveryApiTests` (10 tests: search ranking and validation, popular order, explore filters/pagination, categories/top movers, status, all history ranges + sparkline + bad range + missing instrument, stream reject and SSE content).
- Smoke (real containers): `MarketDataSmokeTests` 2/2 passed including new `MarketData_Discovery_Journey_Search_Popular_Explore_History_And_Stream`.
- Live curl verification on the smoke stack: signup/verify/login, `/status` (NASDAQ closed, nextOpen 2026-12-01T14:30Z correct for 16:00 ET close; NYSE unknown), `/popular`, `/search`, `/explore` pagination, `/categories`, `/top-movers`, all six history ranges with ordered points (all=200 points at 1wk), sparkline=40, batch `/prices`, SSE stream emitting `event: prices` with `sample-aapl`, 400 on unknown stream symbols and oversized symbol lists.
- Price agreement: `sample-aapl` returned `79.38` identically via `/prices`, `/popular`, `/explore`, `/search` and the SSE stream in the same window.

## Honest gaps

- `watched` on search results is hardcoded `false`; Phase 5 wires the real flag (spec defers it).
- Explore `tokenized` flag is `null` on items (only computed when the filter is used or in search); populated `true`/`false` in search results.
- Market status covers only configured exchanges; unconfigured exchanges report `unknown` by design.
- SSE is one-way server push; no client resume cursor (clients refetch `/prices` on reconnect).
- The provider remains the fake/demo feed; real provider selection is still open research (backlog).
- `dailyChangePercent` precision follows stored decimals; no rounding is applied.
