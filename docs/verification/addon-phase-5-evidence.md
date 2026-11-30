# Phase 5 evidence: Watchlist

Spec: `addon_verify_phase/05_Watchlist.md`. Branch `addon/phase-05-watchlist`.
Raw HTTP transcript: `addon-phase-5-raw-http.log` (script `scripts/phase-5-watchlist-evidence.sh`).

## Verification before implementation

Existing coverage found and kept: `WatchlistItem` storage, `PUT/DELETE/GET /api/v1/watchlist`,
per-user advisory lock, `WatchlistMaximum` cap (`portfolio.watchlist_full`, 422), ownership
filtering, idempotent add/remove, delisted instruments still listed as `unavailable`,
`PortfolioWatchlistTests` (cap under 60 parallel adds) and `PortfolioSmokeTests`.

Gaps closed this phase:

- List rows carried no market movement or chart data. `WatchlistEntry` now carries
  `dailyChange`, `dailyChangePercent` and `sparkline` (decimated closes).
- Per-row `FindInstrumentAsync` lookups (N+1) replaced by one batched
  `ICatalog.ListInstrumentsAsync` call; prices and sparklines are also batched.
- Phase 4 discovery lists hardcoded `watched: false`. A new `IWatchlistDirectory`
  seam lets MarketData ask for the caller's watched ids in one query; Portfolio
  registers the real implementation, MarketData falls back to an empty directory
  when the Portfolio module is not wired.
- No paginated variant. `GET /api/v1/watchlist/page?limit=&cursor=` returns
  `items`, `nextCursor`, `hasMore` in added order.

## What was built

- `IMarketData.GetSparklinesAsync(instrumentIds, maxPoints)` implemented in
  `CandleService.GetSparklineClosesAsync`: one batched cached read over a 90-day
  window, decimated to at most `maxPoints` (default 40, clamp 2-200); instruments
  with almost no history go through the normal candle fill path. Disabled market
  data returns empty series.
- `ICatalog.ListInstrumentsAsync(ids)`: batch lookup including non-active
  instruments, used by the watchlist projector.
- `IWatchlistDirectory.GetWatchedInstrumentIdsAsync(userId)` in MarketData
  contracts; `EmptyWatchlistDirectory` default, `WatchlistDirectory` (Portfolio)
  override reading `portfolio.watchlist_items`.
- `MarketExploreService` search/popular/explore/top-movers take the caller's
  `userId` and set `watched` from one directory query per request.
- `WatchlistEntry` gained `DailyChange`, `DailyChangePercent`, `Sparkline`;
  `IPortfolio.GetWatchlistPageAsync` + `WatchlistPage` record; page endpoint.
- Cursor encodes `addedAtTicks|instrumentId`; pagination runs in memory over the
  capped watchlist because `string.CompareOrdinal` does not translate to SQL.

## Tests

- Unit: 873 passed. Architecture: 109 passed. Build: 0 warnings.
- Integration (real PostgreSQL): 16 passed across `PortfolioWatchlistTests` and
  `MarketDataDiscoveryApiTests`, including new coverage:
  - `Watchlist_Page_Walks_Added_Order_With_Cursor` (5 items, limit 2, 3 pages)
  - list rows assert `dailyChange`, `dailyChangePercent` strings and non-empty
    `sparkline`
  - `Watched_flag_tracks_the_callers_watchlist` (search, explore, popular;
    other user still sees `watched: false`)
- Live HTTP against the smoke stack (`docker compose -f docker-compose.yml -f
  docker-compose.smoke.yml`): full journey in the raw log - sign-up, verify,
  login, scenario seed, 3 adds + idempotent re-add, list with price/change/
  sparkline, `page?limit=2` + cursor follow, `watched: true` on explore and
  search for the caller only, 404 on unknown instrument, idempotent deletes.

## Honest gaps

- Sparkline series come from cached or freshly fetched 1d candles; with no candle
  history the series is empty rather than an error, matching "unavailable"
  labeling elsewhere.
- `watched` on `top-movers` is wired but not separately asserted in tests; it
  shares the same code path as explore.
- The assistant `get_watchlist` tool payload intentionally keeps its existing
  field set (price label only); sparkline/change are available to it if needed.
