# Phase 13 evidence: market insights

Scope: new Insights module - insight cards with mandatory FACT/interpretation
labels, ingestion job with dedup and ticker linking, price-move percent from
the market data latest price, feed with cursor pagination and filters,
personalized boost, detail endpoint, licensed-image field, standing
disclaimer, operator unpublish, no investment advice.

Raw HTTP log: `docs/verification/addon-phase-13-raw-http.log`
Script: `scripts/phase-13-insights-evidence.sh`
Stack: `docker-compose.yml` + `docker-compose.smoke.yml`, project
`askvest-smoke`, API on `localhost:5081`, sample catalog loaded
(`sample-hostile-fixture` = SHFX, `sample-aapl` = SAPL).

## What was built (no insights module existed)

- `src/Modules/AskVest.Modules.Insights` per the module blueprint: own
  `insights` schema, `__ef_migrations_history`, `ProvisionSchema` grants,
  design-time factory, options, contracts-only cross-module use
  (Catalog, MarketData, Portfolio, Ledger Book enum).
- `insights.insights` table: kind, label, headline, headline_key, summary,
  image_link, source_name, source_link, source_ref, percent_move,
  instrument_ids text[], status, published_at, timestamps, xmin.
  Check constraints: label in (fact, interpretation), kind in
  (earnings, price_move, dividend, other), status in (published,
  unpublished), and `label <> 'fact' OR source_link IS NOT NULL`.
- `IInsightSource` seam + `FakeInsightSource` (three deterministic items,
  refused in Production). `InsightIngestionJob` (BackgroundService,
  advisory lock `2026120114L`, `Insights:IngestionIntervalMinutes`) calls
  `InsightIngestionService`: validates items, dedupes on `source_ref`
  (unique index) and normalized `headline_key`, resolves symbols to
  catalog instrument ids, stamps `percentMove` from
  `IMarketData.GetLatestPriceAsync().DailyChangePercent` for `price_move`
  items, and re-links instrument ids on repeat fetches when an earlier run
  resolved none (for example before the catalog was seeded).
- `InsightFeedService` + `GET /api/v1/insights` (kind, instrumentId,
  personalized, cursor, limit) and `GET /api/v1/insights/{id}`. Cursor is
  opaque (publishedAt|id, base64). Personalized mode boosts items whose
  instrument ids intersect the caller's real-book holdings plus watchlist.
- `IInsightsOperator` (scoped contract, not HTTP): unpublish/republish.
- Response carries `disclaimer` on every feed and detail payload.

## Verified live over HTTP (raw log)

- Unauthenticated `GET /api/v1/insights` refused.
- Signup/verify/login, then feed returns 3 published items with disclaimer,
  labels (2 fact, 1 interpretation), source names/links, publishedAt,
  instrumentIds resolved to real catalog ids (`sample-hostile-fixture`,
  `sample-aapl`).
- `percentMove: "0.1174"` on the `price_move` item, computed from the live
  latest price at publish time; money-style decimals serialize as strings.
- `kind=earnings` / `kind=price_move` filters return the matching single
  item; `kind=bogus` falls back to the unfiltered feed (documented choice).
- `instrumentId=sample-aapl` returns only the SAPL-linked item.
- `limit=2` pages with `hasMore: true` + `nextCursor`; the cursor page
  returns the remaining item with `hasMore: false` and no repeats.
- Detail endpoint returns the item plus disclaimer; unknown id -> 404
  `resource.not_found`.
- Personalized feed after `PUT /watchlist/sample-aapl`: the SAPL item
  sorts first with `boosted: true`; unpersonalized feed shows all
  `boosted: false`.
- Operator path proven at the state level: flipping
  `insights.insights.status` to `unpublished` empties the `kind=other`
  feed; restoring `published` brings it back. `IInsightsOperator` itself
  is covered by integration tests (unpublish hides item from feed and
  detail, republish restores).
- Integrity: inserting a `fact` row without `source_link` is rejected by
  `ck_insights_fact_source`; `source_ref` has no duplicates.

## Verified by tests

- `tests/AskVest.IntegrationTests/Insights/InsightsApiTests.cs` (4 tests):
  feed shape/labels/disclaimer/ticker links, kind+ticker filters and cursor
  pagination, detail + unpublished hidden (operator contract), personalized
  boost via watchlist. `InsightsSchemaTests`: migrations re-apply as no-op.
- `tests/AskVest.UnitTests/Insights/InsightTextTests.cs`: headline key
  normalization and kind set.
- `tests/AskVest.ArchitectureTests/InsightsBoundaryTests.cs`: allowed
  references, contracts-only cross-module use, public surface, no external
  references to internals.
- Suite totals this phase: 887 unit, 117 architecture, 5 insights
  integration tests, all green; full solution builds with 0 warnings.

## Honest gaps

- The only source is the deterministic fake; a real provider adapter is
  future work behind `IInsightSource` (config refuses unknown providers).
- Operator unpublish is contract-only by design (no admin HTTP surface
  exists yet); live evidence flips the status column directly, and the
  read-path hiding is proven over HTTP.
- `percentMove` is null when no usable latest price exists for the linked
  instrument (honest absence, not fabricated).
- Images are stored as licensed-source URLs only (`image_link`); there is
  no image proxy or fallback renderer - the app renders its own fallback
  when null.
- Invalid `kind` filter values are ignored rather than rejected (feed
  returns unfiltered); noted for a possible stricter contract later.
