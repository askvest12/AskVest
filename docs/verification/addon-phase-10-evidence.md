# Phase 10 evidence: disclosures and consents

Scope: `addon_verify_phase/10_Disclosures_and_Consents.md` on branch
`addon/phase-10-disclosures-consents`. Raw HTTP log:
`docs/verification/addon-phase-10-raw-http.log` (script
`scripts/phase-10-disclosures-evidence.sh` against the smoke stack on
`http://localhost:5081`).

## Step 1 findings (what already existed)

| Item | Before |
|---|---|
| Versioned documents | Complete: `Compliance:Documents` config entries `{Type, Version, Url, Sha256, RequiredFor}`; types `terms`, `privacy` (practice), `risk_disclosure`, `token_disclosure` (real), `ai_processing` (assistant). |
| Acceptance records | Complete shape already: `consent_records` rows carry document type, version, content hash, `accepted_at`, IP and user agent; unique per user+type+version. |
| Append-only | Partial: `compliance_events` was append only; `consent_records` was not. Fixed by migration `ConsentRecordsAppendOnly`. |
| Required/unaccepted listing | Complete: `GET /api/v1/compliance/documents` lists every configured document with the current-version `accepted` flag; a superseded version flips the flag back to false. |
| Acceptance endpoint | Complete: `POST /api/v1/compliance/consents` validates type+version+sha256 against current config, is idempotent per version, returns `compliance.consent_version_mismatch` (409) on any stale or unknown entry. |
| Tokenized flag + issuer terms on surfaces | Missing on catalog instrument detail, portfolio holdings and practice positions. Market data explore/search items already exposed `tokenized`. |
| Purchase guard | Missing: nothing enforced per-instrument disclosures before a buy. Added `IConsentGuard` for Phase 12. |
| Real-money gate | Already complete via route policies: `/api/v1/real/*` requires `risk_disclosure` + `token_disclosure` at current versions through `RealEligible`. |

## Step 2 changes

- `ComplianceOptions` validator accepts `RequiredFor = "purchase"`; such
  documents never appear in `practice`/`real`/`assistant` eligibility
  blockers (`EligibilityEvaluator.MissingConsents` matches the scope
  exactly).
- New contract `IConsentGuard.EnsureAcceptedAsync(userId, documentTypes)`
  (`Services/ConsentGuard.cs`): succeeds only when every listed type is
  configured and accepted at its current version; unconfigured types count
  as missing; failures are `compliance.not_eligible` with one
  `consent_required` detail per missing type. Phase 12 calls it before a
  tokenized purchase with `token_disclosure` + `issuer_terms:{issuerId}`.
- Issuer terms convention: document type `issuer_terms:{issuerId}`,
  `RequiredFor: "purchase"`. The smoke stack carries a placeholder entry
  for the sample issuer via `Compliance__Documents__5__*` env vars in
  `docker-compose.smoke.yml` (kept out of `appsettings.Development.json`
  so test factories, which merge that file, keep exactly five documents);
  legal text remains a placeholder pending the user's lawyer (spec: do
  not invent legal text).
- Migration `20261201032004_ConsentRecordsAppendOnly`: `consent_records`
  loses UPDATE/DELETE for `askvest_app` via
  `SchemaAccess.RestrictToAppendOnly`.
- `ICatalog.ListInstrumentDisclosuresAsync(instrumentIds)` batch contract
  returning `{Tokenized, IssuerId, IssuerLegalName,
  IssuerLegalDocumentLinks, DisclosureDocumentLink}` per instrument.
- `GET /api/v1/catalog/instruments/{id}` now returns a `disclosure`
  object `{tokenized, issuerTermsUrl, disclosureUrl}`.
- `PortfolioHolding` and practice position items expose `tokenized`,
  `issuerTermsLink`, `disclosureLink` (batched catalog lookups, no N+1).

## Step 3 verification

Automated tests:

- `ConsentGuardTests` (2 integration tests): guard refuses with
  `compliance.not_eligible` before acceptance, succeeds after, treats
  unconfigured types and superseded versions as missing, and proves
  purchase-scoped docs never appear in eligibility blockers.
- `CompliancePrivilegeTests.AppRole_CanInsertButNotUpdateOrDeleteConsentRecords`:
  UPDATE/DELETE as `askvest_app` fail with SQLState `42501`.
- `CatalogContractTests.ListInstrumentDisclosures_Reports_Tokenized_And_Issuer_Links`.
- `CatalogApiTests.Instrument_Detail_Exposes_Tokenized_Flag_And_Issuer_Links`.
- `PracticeApiTests.Positions_Expose_Tokenized_Flag_And_Issuer_Links`.
- `ComplianceOptionsValidatorTests.Purchase_RequiredFor_Passes`.
- Existing consent suites (`ComplianceApiTests`) already cover: document
  listing with per-user acceptance, 409 on version/hash/type mismatch,
  idempotent replay, and re-acceptance after a version bump.

Live evidence (raw log):

- New user: `GET /compliance/documents` returns 6 documents including
  `issuer_terms:sample-issuer-north` (`requiredFor: "purchase"`), all
  `accepted: false`.
- Stale version on `terms` and on the issuer-terms doc: both 409
  `compliance.consent_version_mismatch`, nothing recorded.
- Accepting all 6 documents: 200; identical replay with a different
  idempotency key: 200; `consent_records` count stays 6 (no duplicates).
- Post-acceptance listing: all 6 `accepted: true`.
- `consent_records` rows carry version, timestamp, IP and user agent.
- As `askvest_app`: `UPDATE` and `DELETE` on `consent_records` both fail
  `permission denied`; row count unchanged at 6.
- `GET /catalog/instruments/sample-nvda`: `disclosure.tokenized: true`,
  `issuerTermsUrl` and `disclosureUrl` populated from issuer/token data.
- Practice buy of `sample-aapl` then `GET /practice/positions`: position
  carries `tokenized: true`, `issuerTermsLink`, `disclosureLink`.

## Honest gaps

- No purchase endpoint exists yet (Phase 12), so the tokenized-purchase
  refusal cannot be shown over HTTP in this phase; `IConsentGuard` is
  proven by the two integration tests above and is the contract Phase 12
  must call.
- `issuerTermsUrl`/`issuerTermsLink` is the issuer's first configured
  legal document link; issuer legal links are unlabeled, so "first link"
  is the convention until issuers carry labeled document types.
- Document type cap: the consent endpoint limits types to 32 chars, so
  `issuer_terms:{issuerId}` supports issuer ids up to 19 chars; recorded
  in `docs/backlog.md`.
- All document URLs and hashes are marked placeholders; real legal text
  is out of scope per the spec.

## Tests run

- Unit: 884 passed. Architecture: 110 passed.
- Integration (targeted): ConsentGuardTests 2/2, CompliancePrivilegeTests
  5/5, CatalogContractTests 7/7, CatalogApiTests disclosure 1/1,
  PracticeApiTests tokenized positions 1/1. Full ComplianceApiTests,
  CatalogApiTests, PracticeApiTests and PortfolioApiTests suites re-run:
  one unrelated quantity-format flake in
  `Positions_And_Sells_Report_Cost_Basis_Realized_Gain_And_Filters`
  passed on rerun; `Documents_Reflect_Configuration_And_Per_User_Acceptance`
  initially saw the dev-config issuer doc leak into test factories via
  `appsettings.Development.json` array merge and passes after the doc
  moved to smoke-only env config.
- Smoke stack rebuilt (api + migrator images); migration
  `ConsentRecordsAppendOnly` applied and verified in
  `compliance.__ef_migrations_history`.
